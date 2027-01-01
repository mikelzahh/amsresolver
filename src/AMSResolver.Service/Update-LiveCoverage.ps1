param(
    [string]$InstallDirectory = 'C:\AMSResolver',
    [switch]$EnableStandProfiles
)

$ErrorActionPreference = 'Stop'
$html = Join-Path $InstallDirectory 'prototype.html'
$routes = Join-Path $InstallDirectory 'Routes'
$catalog = Join-Path $routes 'routes.json'
foreach ($path in @($html, $catalog)) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing installed file: $path" }
}
$queries = @{
    '217' = 'reconcile-workorders-issued.sql'
    '219' = 'reconcile-material-issues.sql'
    '220' = 'reconcile-labor-entries.sql'
}

$decoded = ConvertFrom-Json -InputObject (Get-Content -Raw -LiteralPath $catalog)
$profiles = @($decoded)
$repairNestedCatalog = $profiles.Count -eq 1 -and $profiles[0] -is [array]
if ($repairNestedCatalog) {
    $profiles = @($profiles[0])
}
if (!$profiles.Count -or @($profiles | Where-Object { !$_.code -or !$_.channelId }).Count) {
    throw "Invalid route catalog: $catalog"
}
$changed = $repairNestedCatalog
if ($EnableStandProfiles) {
    foreach ($code in $queries.Keys) {
        $profile = @($profiles | Where-Object { $_.code -eq $code })
        if ($profile.Count -ne 1) { throw "Expected one installed route profile for $code." }
        if (!$profile[0].reconciliationCheck) {
            $query = $queries[$code]
            $source = Join-Path $PSScriptRoot $query
            $destination = Join-Path $routes $query
            if (!(Test-Path -LiteralPath $destination)) { Copy-Item -LiteralPath $source -Destination $destination }
            $profile[0] | Add-Member -NotePropertyName reconciliationCheck -NotePropertyValue @{queryFile=$query} -Force
            $changed = $true
        }
    }
}

$stamp = [guid]::NewGuid().ToString('N')
$newHtml = "$html.$stamp.tmp"
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'prototype.html') -Destination $newHtml
if ($changed) {
    $newCatalog = "$catalog.$stamp.tmp"
    [IO.File]::WriteAllText($newCatalog, (ConvertTo-Json -InputObject $profiles -Depth 20), [Text.UTF8Encoding]::new($false))
    [IO.File]::Replace($newCatalog, $catalog, "$catalog.$stamp.bak")
    Write-Output "Route profile backup: $catalog.$stamp.bak"
}
[IO.File]::Replace($newHtml, $html, "$html.$stamp.bak")
Write-Output "HTML backup: $html.$stamp.bak"
Write-Output 'Refresh the AMSResolver page. No service restart is required.'
