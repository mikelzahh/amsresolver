$ErrorActionPreference = 'Stop'
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run PowerShell as Administrator.' }
if ($env:COMPUTERNAME -ne 'ALD-MRO-PROD') { throw 'Run this installer on ALD-MRO-PROD.' }

$name = 'AMSResolver'
$exe = 'C:\AMSResolver\AMSResolver.Service.exe'
$config = Join-Path $env:ProgramData 'AMSResolver-Production'
$url = 'http://127.0.0.1:8799'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Missing $exe." }
if ((Get-Service -Name $name -ErrorAction SilentlyContinue) -or (Test-Path -LiteralPath $config)) {
    throw 'The AMSResolver service or configuration directory already exists. Review the existing installation.'
}
if (Get-NetTCPConnection -LocalPort 8799 -State Listen -ErrorAction SilentlyContinue) {
    throw 'Port 8799 is in use. Stop only the foreground AMSResolver process before installing.'
}

$credential = Get-Credential -UserName 'ams_monitor' -Message 'SQL login for the production amos database'
if (!$credential -or $credential.UserName -ne 'ams_monitor') { throw 'The installer requires ams_monitor.' }
$connection = [System.Data.SqlClient.SqlConnectionStringBuilder]::new(
    'Server=tcp:ALD-MRO-Prod.seligdar.local,1433;Database=amos;User ID=ams_monitor;Encrypt=True;TrustServerCertificate=False;Connect Timeout=8')
$connection['Password'] = $credential.GetNetworkCredential().Password
$baseSettings = Get-Content -Raw -LiteralPath 'C:\AMSResolver\appsettings.json' | ConvertFrom-Json

New-Item -ItemType Directory -Path $config | Out-Null
& icacls.exe $config /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-19:(OI)(CI)RX' | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Could not restrict the configuration directory. No credentials were written.' }

$settings = @{
    ConnectionStrings = @{ Amos = $connection.ConnectionString; History = '' }
    History = @{ ReadOnly = $false }
    Datagram = @{ WindowsServiceName = 'DatagramRelease'; ActivityTimeoutSeconds = 0 }
    Monitoring = @{ PollSeconds = 120; QueryTimeoutSeconds = 20; Directions = $baseSettings.Monitoring.Directions }
    Kestrel = @{ Endpoints = @{ Http = @{ Url = $url } } }
}
$settings | ConvertTo-Json -Depth 6 | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $config 'appsettings.json')

$binary = '"{0}" --contentRoot "{1}" --environment Production' -f $exe, $config
# New-Service preserves the binary path exactly. Set LocalService before starting it.
New-Service -Name $name -BinaryPathName $binary -StartupType Manual | Out-Null
& sc.exe config $name obj= 'NT AUTHORITY\LocalService'
if ($LASTEXITCODE -ne 0) { throw 'Could not set LocalService. The service was registered but not started.' }
Set-Service -Name $name -StartupType Automatic
Start-Service -Name $name
Get-Service -Name $name
