#Requires -Version 7.0
param(
    [Parameter(Mandatory)]
    [ValidateSet('Install', 'Verify')]
    [string]$Mode,
    [PSCredential]$SqlCredential,
    [string]$SqlServer
)

$ErrorActionPreference = 'Stop'
$name = 'AMSResolverAcceptance'
$folder = Join-Path $env:ProgramData $name
$baseline = Join-Path $folder 'before-restart.json'
$url = 'http://127.0.0.1:8798'

function Get-AcceptanceState {
    $service = Get-CimInstance Win32_Service -Filter "Name='$name'"
    if (!$service -or $service.State -ne 'Running' -or $service.StartMode -ne 'Auto') {
        throw 'The test service must be running with automatic startup.'
    }
    $process = Get-Process -Id $service.ProcessId
    $listener = Get-NetTCPConnection -LocalAddress '127.0.0.1' -LocalPort 8798 -State Listen
    if ($listener.OwningProcess -ne $service.ProcessId) {
        throw 'The local API port is not owned by the test service.'
    }
    $status = Invoke-RestMethod "$url/api/status" -TimeoutSec 5
    if ($status.sourcePollingEnabled -ne $false -or $status.historyConfigured -ne $true) {
        throw 'Unexpected source polling or history configuration.'
    }
    $polls = @(Invoke-RestMethod "$url/api/history/polls?limit=1" -TimeoutSec 10)
    if (!$polls -or !$polls[0].id) { throw 'Expected existing history in amos_test1.' }
    [pscustomobject]@{
        BootUtc = (Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().ToString('o')
        ProcessStartUtc = $process.StartTime.ToUniversalTime().ToString('o')
        ProcessId = $service.ProcessId
        StartMode = $service.StartMode
        Account = $service.StartName
        LatestPollId = $polls[0].id
    }
}

$principal = [Security.Principal.WindowsPrincipal]::new(
    [Security.Principal.WindowsIdentity]::GetCurrent())
if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script from an elevated PowerShell.'
}

if ($Mode -eq 'Verify') {
    $before = Get-Content -Raw -LiteralPath $baseline | ConvertFrom-Json
    $after = Get-AcceptanceState
    if ([datetimeoffset]$after.BootUtc -le [datetimeoffset]$before.BootUtc -or
        [datetimeoffset]$after.ProcessStartUtc -lt [datetimeoffset]$after.BootUtc -or
        $after.LatestPollId -lt $before.LatestPollId) {
        throw 'Expected a new boot, a service process started on that boot, and retained SQL history.'
    }
    $after | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $folder 'after-restart.json')
    $after
    return
}

if ((Get-CimInstance Win32_Service -Filter "Name='$name'") -or (Test-Path -LiteralPath $folder)) {
    throw 'The test service or its directory already exists. Verify or review the existing installation.'
}
if (Get-NetTCPConnection -LocalPort 8798 -State Listen -ErrorAction SilentlyContinue) {
    throw 'TCP port 8798 is already in use.'
}
$publish = Join-Path $PSScriptRoot 'bin/windows-service-acceptance/publish'
if (!(Test-Path -LiteralPath (Join-Path $publish 'AMSResolver.Service.exe'))) {
    throw 'The test service publish output is missing.'
}
if (!$SqlServer) { $SqlServer = Read-Host 'SQL Server address for amos_test1' }
if (!$SqlCredential) { $SqlCredential = Get-Credential -Message 'SQL login for amos_test1 history' }
if (!$SqlCredential -or [string]::IsNullOrWhiteSpace($SqlServer)) { throw 'SQL connection settings are required.' }

$connection = [System.Data.SqlClient.SqlConnectionStringBuilder]::new()
$connection['Data Source'] = $SqlServer
$connection['Initial Catalog'] = 'amos_test1'
$connection['User ID'] = $SqlCredential.UserName
$connection['Password'] = $SqlCredential.GetNetworkCredential().Password
$connection['Encrypt'] = $true
$connection['TrustServerCertificate'] = $true

New-Item -ItemType Directory -Path $folder | Out-Null
& icacls.exe $folder /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-19:(OI)(CI)RX' | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Could not restrict the service directory permissions.' }
Copy-Item -Path (Join-Path $publish '*') -Destination $folder -Recurse
@{
    History = @{ ReadOnly = $true }
    ConnectionStrings = @{ Amos = ''; History = $connection.ConnectionString }
    Datagram = @{ WindowsServiceName = '' }
    TestNotifications = @{ Webhook = '' }
    Kestrel = @{ Endpoints = @{ Http = @{ Url = $url } } }
} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $folder 'appsettings.json')

$exe = Join-Path $folder 'AMSResolver.Service.exe'
$binary = "`"$exe`" --contentRoot `"$folder`" --History:ReadOnly=true --ConnectionStrings:Amos= --urls $url"
$registration = [System.Diagnostics.ProcessStartInfo]::new('sc.exe')
$registration.UseShellExecute = $false
foreach ($argument in @('create', $name, 'binPath=', $binary, 'start=', 'auto', 'obj=', 'NT AUTHORITY\LocalService')) {
    $registration.ArgumentList.Add($argument)
}
$sc = [System.Diagnostics.Process]::Start($registration)
$sc.WaitForExit()
if ($sc.ExitCode -ne 0) { throw 'Service registration failed.' }
Start-Service -Name $name
$state = $null
for ($attempt = 0; $attempt -lt 15; $attempt++) {
    try { $state = Get-AcceptanceState; break }
    catch {
        if ($attempt -eq 14) { throw }
        Start-Sleep -Seconds 2
    }
}
$state | ConvertTo-Json | Set-Content -LiteralPath $baseline
$state
