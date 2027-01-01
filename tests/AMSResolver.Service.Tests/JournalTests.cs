using AMSResolver.Service;
using Xunit;

public class JournalTests
{
    private static readonly DateTime Now = new(2027, 1, 1, 0, 15, 0);
    private static readonly ChannelMetrics Channel = new("217_TEST", true, false, false, "outgoing", null, true, 600, 0, 0, 600, 601, Now)
    {
        ActivePackageErrorRefs = Enumerable.Range(1,600).Select(i => new ActiveErrorRef(i.ToString(), true, false, Now.AddDays(-1))).ToArray(),
        ActiveIntakeErrorRefs = [new("601",true,true, Now), new("602",false,false,Now.AddDays(-2))]
    };

    [Fact]
    public void ResolutionBeforeCursorAndTotal()
    {
        var manual = new Dictionary<string,ResolvedErrorRecord> { ["package:1"] = new("package","1","217_TEST",null,DateTimeOffset.UtcNow) };
        var ch = Journal.Project(Channel, manual);
        Assert.Equal(599, ch.UnresolvedPackageErrors);
        Assert.Equal(599, ch.DayPackageErrors);
        Assert.Equal(0, ch.MonthPackageErrors);
        var page = Journal.Select([ch], false, "217-test", Now.AddDays(-1), Now, 45);
        Assert.Equal(599,page.Total);
        Assert.Equal(40,page.Ids.Length);
        Assert.Equal(44m,page.Ids.First());
        Assert.Equal("5",page.NextBefore);
        Assert.Equal(3,Journal.Select([ch],false,null,null,null,5).Ids.Length);
    }

    [Fact]
    public void IntakeResolutionDoesNotEraseHistory()
    {
        var ch = Journal.Project(Channel,new Dictionary<string,ResolvedErrorRecord> { ["wearego:601"] = new("wearego","601","217_TEST",null,DateTimeOffset.UtcNow) });
        Assert.Equal(601,ch.IntakeErrors);
        Assert.Equal(1,ch.UnresolvedIntakeErrors);
        Assert.Equal(0,ch.MonthIntakeErrors);
        Assert.Equal(1,Journal.Select([ch],true,null,null,null,null).Total);
        Assert.Empty(Journal.Select([ch],true,null,Now.AddDays(-1),null,null).Ids);
    }

    [Fact]
    public void RecoveryReplacesLastKnownSnapshot()
    {
        var state = new MonitorState();
        var last = new ChannelSnapshot(DateTimeOffset.UtcNow,1,[Channel],0);
        state.Succeeded(last);
        for(var i=0;i<500;i++) state.Failed(DateTimeOffset.UtcNow,"offline");
        Assert.Same(last,state.Read().Snapshot);
        Assert.Equal(500,state.Read().ConsecutiveFailures);
        state.Succeeded(last with { DurationMs=2 });
        Assert.Null(state.Read().Error);
        Assert.Equal(0,state.Read().ConsecutiveFailures);
    }

    [Fact]
    public void AncientErrorsOutsideAttentionWindowDoNotTriggerNeedsAttention()
    {
        var ancient = Now.AddDays(-90);
        var channelWithOldOnly = new ChannelMetrics(
            "208_NOMENCLATURA-GDP-TOIR", true, false, false, "incoming", "catalog", true,
            50, 50, 48, 2, 1, Now, LastCompletedAt: Now)
        {
            ActivePackageErrorRefs = [new("10", false, false, ancient, InAttentionWindow: false)],
            ActiveIntakeErrorRefs = [new("20", false, false, ancient, InAttentionWindow: false)]
        };

        var projected = Journal.Project(channelWithOldOnly, new Dictionary<string, ResolvedErrorRecord>());
        Assert.Equal(ChannelHealth.Ok, projected.HealthStatus);
        Assert.False(projected.NeedsAttention);
        Assert.Equal(0, projected.RecentPackageErrors);
        Assert.Equal(0, projected.RecentIntakeErrors);
        Assert.Equal(1, projected.UnresolvedPackageErrors);
        Assert.Equal(1, projected.UnresolvedIntakeErrors);
    }
}
