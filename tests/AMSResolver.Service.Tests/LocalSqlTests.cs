using AMSResolver.Service;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using System.Diagnostics;
using Xunit;
using Xunit.Abstractions;

public sealed class LocalSqlTests(ITestOutputHelper log)
{
    private sealed class LocalFactAttribute : FactAttribute
    {
        public LocalFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("AMSR_RUN_LOCALDB") != "1")
                Skip = "Opt in with AMSR_RUN_LOCALDB=1. Requires SQL Server LocalDB.";
        }
    }

    private static string LocalDb(string operation,string name)
    {
        var start = new ProcessStartInfo("SqlLocalDB.exe") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(operation);
        start.ArgumentList.Add(name);
        using var process = Process.Start(start)!;
        Assert.True(process.WaitForExit(60000));
        var stdout = process.StandardOutput.ReadToEnd();
        Assert.True(process.ExitCode == 0, operation + ": " + stdout + " " + process.StandardError.ReadToEnd());
        return stdout;
    }

    [LocalFact]
    public async Task IsolatedJournalAndHistory()
    {
        // No supplied server name or ambient connection string is accepted.
        var name = "AMSR_" + Guid.NewGuid().ToString("N");
        LocalDb("create",name);
        try
        {
            LocalDb("start",name);
            // Use the named pipe of this process only, independent of default LocalDB version discovery.
            var info = LocalDb("info",name);
            var pipe = System.Text.RegularExpressions.Regex.Match(info, @"(?i)np:\\\\\.\\pipe\\LOCALDB#[a-z0-9]+\\tsql\\query");
            if (!pipe.Success)
            {
                var errorLog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    @"Microsoft\Microsoft SQL Server Local DB\Instances",name,"error.log");
                if (File.Exists(errorLog))
                    log.WriteLine(string.Join("\n", File.ReadLines(errorLog).TakeLast(24)));
            }
            Assert.True(pipe.Success,info);
            var connectionString = new SqlConnectionStringBuilder
            {
                DataSource = pipe.Value, IntegratedSecurity = true, InitialCatalog = "tempdb",
                Pooling = false, ConnectTimeout = 12, TrustServerCertificate = true
            }.ConnectionString;
            await using var db = new SqlConnection(connectionString);
            await db.OpenAsync();
            async Task Execute(string sql) { await using var cmd = new SqlCommand(sql,db); await cmd.ExecuteNonQueryAsync(); }
            await Execute("CREATE SCHEMA web");
            await Execute("""
                CREATE TABLE web.Channel(ChannelID nvarchar(100));
                CREATE TABLE web.ChannelFilter(ChannelID nvarchar(100), LoadUnload nvarchar(1), IsDisabled int);
                CREATE TABLE web.Delivery(DeliveryID decimal(29,0) PRIMARY KEY, ChannelID nvarchar(100), Created datetime2,
                   Launched datetime2, Completed datetime2, LocalException nvarchar(max), ErrText nvarchar(max), ErrConfirm nvarchar(max),
                   Resolved int, ConfirmationResolved int, Hided int);
                CREATE TABLE web.DeliveryWeAreGo(WeAreGoID decimal(29,0) PRIMARY KEY, Num int, Element nvarchar(50),
                   Created datetime2, ErrText nvarchar(max), SenderSystem nvarchar(20), ReceiverSystem nvarchar(20));
                CREATE TABLE web.[217_TEST](DeliveryID decimal(29,0), entityID int, LocalException nvarchar(20));
                INSERT web.Channel VALUES ('217_TEST'),('219_TEST');
                INSERT web.ChannelFilter VALUES ('217_TEST','u',0),('219_TEST','l',0);
                DECLARE @now datetime2=SYSDATETIME();
                WITH seq AS (SELECT TOP (50000) ROW_NUMBER() OVER(ORDER BY (SELECT NULL)) n FROM sys.all_objects a CROSS JOIN sys.all_objects b)
                INSERT web.Delivery(DeliveryID, ChannelID, Created, Completed, ErrText)
                  SELECT n,'217_TEST',DATEADD(day,-40,@now),CASE WHEN n>600 THEN DATEADD(day,-40,@now) END,
                    CASE WHEN n<=600 THEN 'test' ELSE '  ' END FROM seq;
                INSERT web.Delivery(DeliveryID,ChannelID,Created,ErrText,Resolved,ConfirmationResolved,Hided) VALUES
                    (50001,'217_TEST',DATEADD(minute,-7,@now),NULL,NULL,NULL,NULL),
                    (50002,'217_TEST',@now,'test',1,NULL,NULL),
                    (50003,'217_TEST',@now,'test',NULL,1,NULL),
                    (50004,'217_TEST',@now,'test',NULL,NULL,1),
                    (50005,'217_TEST',@now,'test',NULL,NULL,NULL);
                INSERT web.[217_TEST] VALUES (1,77,'test'),(601,77,NULL),(4,77,'test'),(4,78,'test');
                INSERT web.DeliveryWeAreGo(WeAreGoID, Num, Element, Created, ErrText)
                    SELECT TOP (551) DeliveryID,219,'TEST',@now,'intake' FROM web.Delivery ORDER BY DeliveryID;
                INSERT web.DeliveryWeAreGo(WeAreGoID, Num, Element, Created, ErrText)
                    VALUES (600,217,'TEST',DATEADD(day,-45,@now),'old'),(601,999,'TEST',@now,'unmapped');
                CREATE TABLE dbo.Incident(Id bigint PRIMARY KEY, CheckKey nvarchar(50), [Rule] char(3), OpenedAt datetime2,
                    LastFailureAt datetime2, ResolvedAt datetime2, Detail nvarchar(100));
                INSERT dbo.Incident SELECT TOP(200) DeliveryID,'queue/217','M07',@now,@now,
                  CASE WHEN DeliveryID > 65 THEN @now END,NULL FROM web.Delivery ORDER BY DeliveryID;
                """);

            var source = new SqlMonitorSource(connectionString);
            var packages = new SqlPackageSource(connectionString);
            var history = new SqlHistoryStore(connectionString,NullLogger<SqlHistoryStore>.Instance);
            var times = new List<long>();
            var watch = Stopwatch.StartNew();
            var snapshot = await source.ReadAsync(new(),default);
            times.Add(watch.ElapsedMilliseconds);
            var channel = snapshot.Channels.Single(c=>c.ChannelId=="217_TEST");
            Assert.False(channel.RetryCheckIncomplete);
            Assert.Equal(600,channel.UnresolvedPackageErrors);
            Assert.Equal(1,channel.DayPackageErrors);
            Assert.Equal(1,channel.PendingPackages);
            Assert.Equal(1,snapshot.UnmappedIntakeErrors);
            Assert.Equal(1,channel.IntakeErrors);
            Assert.Equal(1,channel.UnresolvedIntakeErrors);
            Assert.Contains(channel.ActivePackageErrorRefs, row => row.Id == "4");
            var manual = new Dictionary<string,ResolvedErrorRecord> {
                ["package:2"] = new("package","2","217_TEST",null,DateTimeOffset.UtcNow),
                ["wearego:1"] = new("wearego","1","219_TEST",null,DateTimeOffset.UtcNow)
            };
            var adjusted = snapshot.Channels.Select(c=>Journal.Project(c,manual)).ToArray();
            Assert.Equal(599,adjusted[0].UnresolvedPackageErrors);
            Assert.Equal(550,adjusted[1].UnresolvedIntakeErrors);
            foreach (var intake in new[]{false,true})
            {
                decimal? before = null;
                var all = new HashSet<string>();
                watch.Restart();
                do
                {
                    var page = Journal.Select(adjusted,intake,null,null,null,before);
                    var ids = intake
                        ? (await packages.ReadWeAreGoErrorsAsync(null,before,20,default,ids:page.Ids)).Items.Select(i=>i.Id)
                        : (await packages.ReadErrorsAsync(null,before,20,default,openOnly:true,ids:page.Ids)).Packages.Select(p=>p.DeliveryId);
                    Assert.Equal(page.Ids.Select(i=>i.ToString()),ids);
                    foreach(var id in ids) Assert.True(all.Add(id));
                    before = page.NextBefore == null ? null : decimal.Parse(page.NextBefore);
                } while(before != null);
                Assert.Equal(intake?551:599,all.Count);
                Assert.DoesNotContain("1",all);
                log.WriteLine("All pages of {0} entries: {1} ms",all.Count,watch.ElapsedMilliseconds);
            }
            var last = await packages.ReadErrorsAsync(null,10,20,default);
            Assert.Equal("601",last.Packages.Single(p=>p.DeliveryId=="1").SupersededByDeliveryId);
            Assert.Null(last.Packages.Single(p=>p.DeliveryId=="4").SupersededByDeliveryId);
            await Execute("INSERT web.[217_TEST] VALUES (601,78,NULL);");
            var completeRetry = await source.ReadAsync(new(),default);
            Assert.DoesNotContain(completeRetry.Channels[0].ActivePackageErrorRefs, row => row.Id == "4");
            var afterRetry = await packages.ReadErrorsAsync(null,10,20,default);
            Assert.Equal("601",afterRetry.Packages.Single(p=>p.DeliveryId=="4").SupersededByDeliveryId);
            Assert.Equal(65,await history.OpenIncidentCountAsync(default));
            Assert.Equal(65,(await history.IncidentsAsync(50,default,true)).Count);
            Assert.Single(await history.IncidentsAsync(50,default,id:190));
            Assert.Equal(50,(await history.IncidentsAsync(50,default)).Count);
            await Execute("UPDATE web.Delivery SET Resolved=1 WHERE DeliveryID=3;");
            for(int i=0;i<5;i++)
            {
                watch.Restart();
                var next = await source.ReadAsync(new(),default);
                times.Add(watch.ElapsedMilliseconds);
                Assert.Equal(598,next.Channels[0].UnresolvedPackageErrors);
            }
            log.WriteLine("50005 deliveries, 553 intake, 200 incidents. Snapshot ms: {0}",string.Join(", ",times));
        }
        finally
        {
            LocalDb("stop",name);
            LocalDb("delete",name);
        }
    }
}
