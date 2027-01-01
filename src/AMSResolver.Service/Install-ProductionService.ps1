param(
    [string]$TargetComputer = '',
    [string]$SqlServer = 'ALD-MRO-Prod.seligdar.local,1433',
    [string]$Database = 'amos',
    [string]$SqlUser = 'ams_monitor',
    [switch]$TrustServerCertificate,
    [string]$InstallDir = 'C:\AMSResolver',
    [string]$ConfigDir = (Join-Path $env:ProgramData 'AMSResolver-Production'),
    [string]$ServiceName = 'AMSResolver',
    [int]$Port = 8799,
    [string]$DatagramServiceName = 'DatagramRelease',
    [string]$InstanceName = '',
    [switch]$CleanCatalog,
    [string]$ProjectConfigPath = '',
    [string]$ProjectRoutesDir = ''
)

$ErrorActionPreference = 'Stop'
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run PowerShell as Administrator.' }
if ($TargetComputer -and $env:COMPUTERNAME -ine $TargetComputer) {
    throw "Run this installer on '$TargetComputer' (current host: '$env:COMPUTERNAME')."
}
if (!$TargetComputer -and $SqlServer -eq 'ALD-MRO-Prod.seligdar.local,1433' -and $env:COMPUTERNAME -ne 'ALD-MRO-PROD') {
    throw 'Pass -SqlServer <host,port> (and optionally -TargetComputer) when installing on a new project server.'
}

$exe = Join-Path $InstallDir 'AMSResolver.Service.exe'
$payloadSource = Join-Path $PSScriptRoot 'payload'
$url = "http://127.0.0.1:$Port"

if ((Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) -or (Test-Path -LiteralPath $ConfigDir)) {
    throw "The '$ServiceName' service or configuration directory '$ConfigDir' already exists. Review the existing installation."
}
if (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue) {
    throw "Port $Port is in use. Stop any foreground process on port $Port or choose another -Port."
}

if (!(Test-Path -LiteralPath $exe -PathType Leaf)) {
    if (Test-Path -LiteralPath (Join-Path $payloadSource 'AMSResolver.Service.exe') -PathType Leaf) {
        New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
        Copy-Item -Path (Join-Path $payloadSource '*') -Destination $InstallDir -Recurse -Force
    } else {
        throw "Missing $exe and no .\payload folder found next to installer."
    }
}

$routesDest = Join-Path $InstallDir 'Routes'
New-Item -ItemType Directory -Path $routesDest -Force | Out-Null
if ($ProjectRoutesDir) {
    if (!(Test-Path -LiteralPath $ProjectRoutesDir -PathType Container)) {
        throw "ProjectRoutesDir not found: $ProjectRoutesDir"
    }
    Copy-Item -Path (Join-Path $ProjectRoutesDir '*') -Destination $routesDest -Recurse -Force
    Set-Content -Encoding UTF8 -LiteralPath (Join-Path $routesDest 'project-routes.marker') -Value "Custom project routes installed $(Get-Date -Format o)"
} elseif ($CleanCatalog) {
    Set-Content -Encoding UTF8 -LiteralPath (Join-Path $routesDest 'routes.json') -Value '[]'
    Set-Content -Encoding UTF8 -LiteralPath (Join-Path $routesDest 'monthly-coverage.json') -Value '[]'
    Set-Content -Encoding UTF8 -LiteralPath (Join-Path $routesDest 'project-routes.marker') -Value "Clean project catalog initialized $(Get-Date -Format o)"
}

$credential = Get-Credential -UserName $SqlUser -Message "SQL login ($SqlUser) for database '$Database' on '$SqlServer'"
if (!$credential) { throw 'SQL credentials are required.' }
$connection = [System.Data.SqlClient.SqlConnectionStringBuilder]::new(
    "Server=tcp:$SqlServer;Database=$Database;User ID=$($credential.UserName);Encrypt=True;Connect Timeout=8")
$connection['TrustServerCertificate'] = [bool]$TrustServerCertificate
$connection['Password'] = $credential.GetNetworkCredential().Password

$baseSettingsPath = Join-Path $InstallDir 'appsettings.json'
$baseDirections = @{}
if (!$CleanCatalog -and (Test-Path -LiteralPath $baseSettingsPath -PathType Leaf)) {
    $baseSettings = Get-Content -Raw -Encoding UTF8 -LiteralPath $baseSettingsPath | ConvertFrom-Json
    if ($baseSettings.Monitoring -and $baseSettings.Monitoring.Directions) {
        $baseDirections = $baseSettings.Monitoring.Directions
    }
}

$monitoringSection = @{
    PollSeconds        = 120
    QueryTimeoutSeconds = 20
    AttentionDays      = 30
    UseDefaultCatalog  = (-not [bool]$CleanCatalog)
    Directions         = $baseDirections
}
if ($CleanCatalog) {
    $monitoringSection['MovementEvidenceChannels'] = @()
}

$settings = @{
    ConnectionStrings = @{ Amos = $connection.ConnectionString; History = '' }
    History           = @{ ReadOnly = $false }
    Datagram          = @{ WindowsServiceName = $DatagramServiceName; ActivityTimeoutSeconds = 0 }
    Monitoring        = $monitoringSection
    Features          = @{
        InstanceName         = $(if ($InstanceName) { $InstanceName } else { $null })
        EnableCoverage       = (-not [bool]$CleanCatalog)
        EnableWorkOrderTrace = $true
    }
    Kestrel           = @{ Endpoints = @{ Http = @{ Url = $url } } }
}

if ($ProjectConfigPath) {
    if (!(Test-Path -LiteralPath $ProjectConfigPath -PathType Leaf)) {
        throw "ProjectConfigPath not found: $ProjectConfigPath"
    }
    $overlay = Get-Content -Raw -Encoding UTF8 -LiteralPath $ProjectConfigPath | ConvertFrom-Json
    foreach ($prop in $overlay.PSObject.Properties) {
        if ($prop.Name -notin @('ConnectionStrings', 'Kestrel')) {
            $settings[$prop.Name] = $prop.Value
        }
    }
    if (!(Test-Path -LiteralPath (Join-Path $routesDest 'project-routes.marker'))) {
        Set-Content -Encoding UTF8 -LiteralPath (Join-Path $routesDest 'project-routes.marker') -Value "Custom project config installed $(Get-Date -Format o)"
    }
}

New-Item -ItemType Directory -Path $ConfigDir -Force | Out-Null
& icacls.exe $ConfigDir /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-19:(OI)(CI)RX' | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Could not restrict the configuration directory. No credentials were written.' }

$settings | ConvertTo-Json -Depth 10 | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $ConfigDir 'appsettings.json')

$binary = '"{0}" --contentRoot "{1}" --environment Production' -f $exe, $ConfigDir
# New-Service preserves the binary path exactly. Set LocalService before starting it.
New-Service -Name $ServiceName -BinaryPathName $binary -StartupType Manual | Out-Null
& sc.exe config $ServiceName obj= 'NT AUTHORITY\LocalService'
if ($LASTEXITCODE -ne 0) { throw 'Could not set LocalService. The service was registered but not started.' }
Set-Service -Name $ServiceName -StartupType Automatic
Start-Service -Name $ServiceName
Get-Service -Name $ServiceName
