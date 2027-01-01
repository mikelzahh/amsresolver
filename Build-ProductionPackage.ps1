<#
.SYNOPSIS
    Builds the React client, runs automated .NET tests, publishes the Release service,
    and packs AMSResolver-prod.local.zip ready for deployment on ALD-MRO-PROD.
#>
param(
    [switch]$SkipTests,
    [switch]$NoRestore,
    [string]$OutputZip = (Join-Path $PSScriptRoot 'AMSResolver-prod.local.zip')
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$webDir = Join-Path $root 'src\AMSResolver.Web'
$serviceProj = Join-Path $root 'src\AMSResolver.Service\AMSResolver.Service.csproj'
$testsProj = Join-Path $root 'tests\AMSResolver.Service.Tests\AMSResolver.Service.Tests.csproj'
$buildRoot = Join-Path $root ('build.local.' + [Guid]::NewGuid().ToString('N'))
$pubDir = Join-Path $buildRoot 'publish'
$prodDir = Join-Path $buildRoot 'package'
if (Test-Path -LiteralPath $OutputZip) {
    throw 'Archive already exists. Supply a new path using -OutputZip to preserve the previous build.'
}
$payloadDir = Join-Path $prodDir 'payload'

Write-Host '==> 1/4 Building React web client...' -ForegroundColor Cyan
& npm.cmd --prefix $webDir run build
if ($LASTEXITCODE -ne 0) { throw "Frontend build failed with exit code $LASTEXITCODE." }

if (-not $SkipTests) {
    Write-Host '==> 2/4 Running frontend & .NET automated tests...' -ForegroundColor Cyan
    & npm.cmd --prefix $webDir test
    if ($LASTEXITCODE -ne 0) { throw "Frontend tests failed with exit code $LASTEXITCODE." }
    $testArgs = @('test', $testsProj)
    if ($NoRestore) { $testArgs += '--no-restore' }
    & dotnet @testArgs
    if ($LASTEXITCODE -ne 0) { throw "dotnet test failed with exit code $LASTEXITCODE." }
} else {
    Write-Host '==> 2/4 Skipping tests (-SkipTests).' -ForegroundColor Yellow
}

Write-Host '==> 3/4 Publishing Release build of AMSResolver.Service...' -ForegroundColor Cyan
$gitSha = $null
try {
    $candidate = (& git -C $root rev-parse --short=10 HEAD 2>$null)
    if ($LASTEXITCODE -eq 0 -and $candidate) { $gitSha = $candidate.Trim() }
} catch { $gitSha = $null }
$pubArgs = @('publish', $serviceProj, '-c', 'Release', '-o', $pubDir)
if ($gitSha) { $pubArgs += "-p:SourceRevisionId=$gitSha" }
if ($NoRestore) { $pubArgs += '--no-restore' }
& dotnet @pubArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }

Write-Host '==> 4/4 Assembling and verifying production archive...' -ForegroundColor Cyan

New-Item -ItemType Directory -Path $payloadDir -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $root 'src\AMSResolver.Service\Install-ProductionService.ps1') -Destination $prodDir -Force
Copy-Item -LiteralPath (Join-Path $root 'src\AMSResolver.Service\Update-ProductionMonitor.ps1') -Destination $prodDir -Force
Copy-Item -LiteralPath (Join-Path $root 'AMSResolver_box_deployment.md') -Destination $prodDir -Force
$templatesSrc = Join-Path $root 'templates'
if (Test-Path -LiteralPath $templatesSrc -PathType Container) {
    Copy-Item -LiteralPath $templatesSrc -Destination (Join-Path $prodDir 'templates') -Recurse -Force
}
Copy-Item -Path (Join-Path $pubDir '*') -Destination $payloadDir -Recurse -Force

# The installer consumes only Monitoring.Directions. Do not copy a developer's settings or state.
$sourceSettings = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root 'src\AMSResolver.Service\appsettings.json') | ConvertFrom-Json
$directions = @{}
foreach ($entry in $sourceSettings.Monitoring.Directions.PSObject.Properties) {
    if ($entry.Value -notin @('incoming','outgoing')) { throw 'Invalid channel direction.' }
    $directions[$entry.Name] = $entry.Value
}
@{Monitoring=@{Directions=$directions}} | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $payloadDir 'appsettings.json')
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $prodDir, $OutputZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

$required = @(
    'Install-ProductionService.ps1',
    'Update-ProductionMonitor.ps1',
    'AMSResolver_box_deployment.md',
    'templates/new-project/project-config.template.json',
    'templates/new-project/Routes/reference-catalog.json',
    'payload/AMSResolver.Service.dll',
    'payload/AMSResolver.Service.exe',
    'payload/AMSResolver.Service.deps.json',
    'payload/AMSResolver.Service.runtimeconfig.json',
    'payload/monitor/index.html',
    'payload/appsettings.json',
    'payload/Routes/routes.json',
    'payload/Routes/monthly-coverage.json',
    'payload/Routes/reference-catalog.json',
    'payload/Routes/coverage/217-workorder.sql'
)

$archive = [System.IO.Compression.ZipFile]::OpenRead($OutputZip)
try {
    $entries = $archive.Entries | Select-Object -ExpandProperty FullName
    foreach ($req in $required) {
        $norm = $req.Replace('/', '\')
        if (-not ($entries -contains $req -or $entries -contains $norm)) {
            throw "Archive verification failed: missing $req"
        }
    }
    if ($entries -match '(^|[\\/])\.history[\\/]|appsettings\..+\.json$') {
        throw 'Archive contains private state or environment settings.'
    }
    $assets = $entries | Where-Object { $_ -like '*monitor*assets*' }
    $zipInfo = Get-Item -LiteralPath $OutputZip
    $hash = (Get-FileHash -LiteralPath $OutputZip -Algorithm SHA256).Hash

    Write-Host ''
    Write-Host "Archive ready: $($zipInfo.FullName)" -ForegroundColor Green
    Write-Host "Size:          $([Math]::Round($zipInfo.Length / 1MB, 2)) MB ($($zipInfo.Length) bytes)"
    Write-Host "Entries:       $($entries.Count)"
    Write-Host "SHA-256:       $hash"
    Write-Host "Web assets:    $($assets -join ', ')"
} finally {
    $archive.Dispose()
}
