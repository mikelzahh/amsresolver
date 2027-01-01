param(
    [switch]$EnableProfileEditing,
    [switch]$PreserveRoutes,
    [switch]$ForceOverwriteRoutes,
    [string]$TargetComputer = '',
    [string]$ServiceName = 'AMSResolver',
    [string]$InstallDir = 'C:\AMSResolver',
    [string]$ConfigDir = 'C:\ProgramData\AMSResolver-Production',
    [int]$Port = 8799
)

$ErrorActionPreference = 'Stop'
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Run PowerShell as Administrator.' }
if ($TargetComputer -and $env:COMPUTERNAME -ine $TargetComputer) {
    throw "Run this updater on '$TargetComputer' (current host: '$env:COMPUTERNAME')."
}

$name = $ServiceName
$install = [IO.Path]::GetFullPath($InstallDir).TrimEnd('\')
$expectedExe = Join-Path $install 'AMSResolver.Service.exe'
$escapedExe = [regex]::Escape($expectedExe)
$url = "http://127.0.0.1:$Port"

$service = Get-CimInstance Win32_Service -Filter "Name='$name'"
if (!$service -or $service.State -ne 'Running' -or
    $service.PathName -notmatch "^(?:`"$escapedExe`"|$escapedExe)(?:\s|$)") {
    throw "Expected the running '$name' service installed in '$install'."
}
$listener = Get-NetTCPConnection -LocalAddress '127.0.0.1' -LocalPort $Port -State Listen
if ($listener.OwningProcess -ne $service.ProcessId) { throw "Port $Port does not belong to the '$name' service." }
$before = Invoke-RestMethod "$url/api/status" -TimeoutSec 5
if (!$before.sourcePollingEnabled -or !$before.lastSuccess -or $before.error) {
    throw 'The current service does not have a successful SQL poll. Deployment stopped before making changes.'
}

$payload = Join-Path $PSScriptRoot 'payload'
$monitor = Join-Path $install 'monitor'
$routes = Join-Path $install 'Routes'
$payloadRoutes = Join-Path $payload 'Routes'
if (!(Test-Path -LiteralPath (Join-Path $monitor "index.html") -PathType Leaf)) { throw "The installed React client was not found: $monitor" }
foreach ($metaFile in @('AMSResolver.Service.deps.json', 'AMSResolver.Service.runtimeconfig.json')) {
    if (!(Test-Path -LiteralPath (Join-Path $install $metaFile) -PathType Leaf)) { throw "Missing installed metadata: $metaFile." }
    if (!(Test-Path -LiteralPath (Join-Path $payload $metaFile) -PathType Leaf)) { throw "Missing package metadata: $metaFile." }
}
$installedRuntime = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $install 'AMSResolver.Service.runtimeconfig.json') | ConvertFrom-Json
$packageRuntime = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $payload 'AMSResolver.Service.runtimeconfig.json') | ConvertFrom-Json
if ($installedRuntime.runtimeOptions.tfm -ne $packageRuntime.runtimeOptions.tfm) {
    throw "Incompatible target framework: installed '$($installedRuntime.runtimeOptions.tfm)' vs package '$($packageRuntime.runtimeOptions.tfm)'."
}
if (!(Test-Path -LiteralPath (Join-Path $payload 'monitor/index.html') -PathType Leaf)) {
    throw 'The React client is missing from this package.'
}

$escapedConfigDir = [regex]::Escape([IO.Path]::GetFullPath($ConfigDir).TrimEnd('\'))
$editorConfig = Join-Path $ConfigDir 'appsettings.Production.json'
if ($EnableProfileEditing) {
    if ($service.PathName -notmatch "--contentRoot\s+`"$escapedConfigDir`"\s+--environment\s+Production(?:\s|$)") {
        throw 'Unexpected production configuration directory or environment.'
    }
    if (Test-Path -LiteralPath $editorConfig) { throw "Editor setting must be merged by an administrator: $editorConfig" }
}
$editorConfigCreated = $false

$hasCustomRoutesMarker = Test-Path -LiteralPath (Join-Path $routes 'project-routes.marker') -PathType Leaf
$keepProjectRoutes = ($PreserveRoutes -or $hasCustomRoutesMarker) -and (-not $ForceOverwriteRoutes)

$stamp = [guid]::NewGuid().ToString('N')
$backup = Join-Path $install ("backup-react-" + $stamp)
$runtimeBackup = Join-Path $backup 'runtime'
$stagedMonitor = Join-Path $install ("monitor-stage-" + $stamp)
New-Item -ItemType Directory -Path $runtimeBackup -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $payload 'monitor') -Destination $stagedMonitor -Recurse

# Collect all binary & runtime metadata files in payload/ (excluding appsettings*.json, monitor/, Routes/)
$payloadRootFull = [IO.Path]::GetFullPath($payload).TrimEnd('\') + '\'
$runtimeCandidates = Get-ChildItem -LiteralPath $payload -Recurse -File | Where-Object {
    $rel = $_.FullName.Substring($payloadRootFull.Length)
    $top = ($rel -split '[\\/]')[0]
    if ($top -in @('monitor', 'Routes')) { return $false }
    if ($_.Name -like 'appsettings*.json') { return $false }
    return ($_.Extension -in @('.dll', '.exe', '.pdb', '.json'))
}

$changedRuntime = @()
foreach ($item in $runtimeCandidates) {
    $rel = $item.FullName.Substring($payloadRootFull.Length)
    $dest = Join-Path $install $rel
    $existed = Test-Path -LiteralPath $dest -PathType Leaf
    $needsCopy = $true
    if ($existed) {
        $srcHash = (Get-FileHash -LiteralPath $item.FullName).Hash
        $dstHash = (Get-FileHash -LiteralPath $dest).Hash
        $needsCopy = ($srcHash -ne $dstHash)
    }
    if ($needsCopy) {
        $bakPath = Join-Path $runtimeBackup $rel
        if ($existed) {
            $bakDir = Split-Path -Parent $bakPath
            if (!(Test-Path -LiteralPath $bakDir -PathType Container)) {
                New-Item -ItemType Directory -Path $bakDir -Force | Out-Null
            }
            Copy-Item -LiteralPath $dest -Destination $bakPath -Force
        }
        $changedRuntime += [PSCustomObject]@{
            RelPath = $rel
            Source  = $item.FullName
            Dest    = $dest
            Backup  = $bakPath
            Existed = $existed
        }
    }
}

$previousMonitor = Join-Path $backup "monitor"
$previousRoutes = Join-Path $backup "Routes"
$monitorBackedUp = $false
$routesUpdated = $false
$appliedRuntime = @()
$monitorInstalled = $false
try {
    Stop-Service -Name $name
    $oldProc = Get-Process -Id $service.ProcessId -ErrorAction SilentlyContinue
    if ($oldProc) { $oldProc.WaitForExit(15000) | Out-Null }

    foreach ($entry in $changedRuntime) {
        $destDir = Split-Path -Parent $entry.Dest
        if (!(Test-Path -LiteralPath $destDir -PathType Container)) {
            New-Item -ItemType Directory -Path $destDir -Force | Out-Null
        }
        Copy-Item -LiteralPath $entry.Source -Destination $entry.Dest -Force
        $appliedRuntime += $entry
    }
    Move-Item -LiteralPath $monitor -Destination $previousMonitor
    $monitorBackedUp = $true
    Move-Item -LiteralPath $stagedMonitor -Destination $monitor
    $monitorInstalled = $true
    if (Test-Path -LiteralPath $payloadRoutes -PathType Container) {
        if (Test-Path -LiteralPath $routes -PathType Container) {
            Copy-Item -LiteralPath $routes -Destination $previousRoutes -Recurse -Force
        } else {
            New-Item -ItemType Directory -Path $routes | Out-Null
        }
        $payloadRoutesFull = [IO.Path]::GetFullPath($payloadRoutes).TrimEnd('\') + '\'
        Get-ChildItem -LiteralPath $payloadRoutes -Recurse -File | ForEach-Object {
            $relRoute = $_.FullName.Substring($payloadRoutesFull.Length)
            $targetRouteFile = Join-Path $routes $relRoute
            if ($keepProjectRoutes -and $_.Extension -eq '.json' -and (Test-Path -LiteralPath $targetRouteFile -PathType Leaf)) {
                return
            }
            $targetDir = Split-Path -Parent $targetRouteFile
            if (!(Test-Path -LiteralPath $targetDir -PathType Container)) {
                New-Item -ItemType Directory -Path $targetDir -Force | Out-Null
            }
            Copy-Item -LiteralPath $_.FullName -Destination $targetRouteFile -Force
        }
        $routesUpdated = $true
    }
    if ($EnableProfileEditing) {
        New-Item -ItemType File -Path $editorConfig -Value '{"RouteProfiles":{"EnableEditing":true}}' | Out-Null
        $editorConfigCreated = $true
    }
    Start-Service -Name $name

    $deadline = (Get-Date).AddSeconds(180)
    $ready = $null
    do {
        try {
            $current = Invoke-RestMethod "$url/api/status" -TimeoutSec 5
            $page = Invoke-WebRequest "$url/monitor/" -UseBasicParsing -TimeoutSec 5
            if ($current.sourcePollingEnabled -and $current.lastSuccess -and
                [datetimeoffset]$current.lastSuccess -gt [datetimeoffset]$before.lastSuccess -and
                !$current.error -and $page.StatusCode -eq 200 -and $page.Content.Contains('/monitor/assets/')) {
                $assetPaths = [regex]::Matches($page.Content, '/monitor/assets/[^" ]+')
                foreach ($assetPath in $assetPaths) {
                    $asset = Invoke-WebRequest ($url + $assetPath.Value) -UseBasicParsing -TimeoutSec 5
                    if ($asset.StatusCode -ne 200) { throw 'A React client asset is unavailable.' }
                }
                $settings = Invoke-RestMethod "$url/api/route-settings" -TimeoutSec 5
                if (!$settings.revision -or ($EnableProfileEditing -and !$settings.editable)) {
                    throw 'Route settings or the requested editor are not available.'
                }
                $root = Invoke-WebRequest "$url/" -UseBasicParsing -TimeoutSec 5
                if (!$root.Content.Contains('/monitor/assets/')) { throw 'The root URL does not open the React client.' }
                $ready = $current
                break
            }
        } catch {
            # The service can take a moment to begin listening.
        }
        Start-Sleep -Seconds 2
    } while ((Get-Date) -lt $deadline)
    if (!$ready) { throw 'The new monitor did not pass the SQL poll and HTTP readiness checks.' }
    Write-Output "AMSResolver is ready: $url/monitor/"
    if ($keepProjectRoutes) { Write-Output "Project-specific Routes/*.json were preserved." }
    Write-Output "Backup directory: $backup"
    $ready | Select-Object version, commit, lastSuccess, sourcePollingEnabled, historyConfigured, error, datagram
} catch {
    $failure = $_
    if ($appliedRuntime.Count -gt 0 -or $monitorBackedUp -or $monitorInstalled -or $routesUpdated) {
        try {
            if ((Get-Service -Name $name).Status -ne 'Stopped') { Stop-Service -Name $name }
            if ($editorConfigCreated) { Remove-Item -LiteralPath $editorConfig }
            if ($routesUpdated -and (Test-Path -LiteralPath $previousRoutes -PathType Container)) {
                $prevRoutesFull = [IO.Path]::GetFullPath($previousRoutes).TrimEnd('\') + '\'
                Get-ChildItem -LiteralPath $previousRoutes -Recurse -File | ForEach-Object {
                    $relPrev = $_.FullName.Substring($prevRoutesFull.Length)
                    $restoreDest = Join-Path $routes $relPrev
                    $restoreDir = Split-Path -Parent $restoreDest
                    if (!(Test-Path -LiteralPath $restoreDir -PathType Container)) {
                        New-Item -ItemType Directory -Path $restoreDir -Force | Out-Null
                    }
                    Copy-Item -LiteralPath $_.FullName -Destination $restoreDest -Force
                }
            }
            if ($monitorInstalled) { Move-Item -LiteralPath $monitor -Destination (Join-Path $backup 'failed-monitor') }
            if ($monitorBackedUp) { Move-Item -LiteralPath $previousMonitor -Destination $monitor }
            foreach ($entry in $appliedRuntime) {
                if ($entry.Existed -and (Test-Path -LiteralPath $entry.Backup -PathType Leaf)) {
                    Copy-Item -LiteralPath $entry.Backup -Destination $entry.Dest -Force
                } elseif (!$entry.Existed -and (Test-Path -LiteralPath $entry.Dest -PathType Leaf)) {
                    Remove-Item -LiteralPath $entry.Dest -Force
                }
            }
            Start-Service -Name $name
            Write-Warning 'The previous AMSResolver version was restored.'
        } catch {
            throw "Update failed: $failure. Rollback failed: $_. Backup directory: $backup"
        }
    } elseif ((Get-Service -Name $name).Status -eq 'Stopped') {
        if (Test-Path -LiteralPath $stagedMonitor -PathType Container) {
            Remove-Item -LiteralPath $stagedMonitor -Recurse -Force -ErrorAction SilentlyContinue
        }
        Start-Service -Name $name
    }
    throw $failure
}
