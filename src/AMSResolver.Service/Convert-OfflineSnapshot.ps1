param(
    [Parameter(Mandatory)]
    [string]$InputFile
)

$ErrorActionPreference = 'Stop'
$chunks = [System.Collections.Generic.List[string]]::new()
$total = 0
foreach ($line in Get-Content -LiteralPath $InputFile) {
    if ($line -notmatch '^\s*AMS1\|(\d{8})\|(\d{8})\|([A-Za-z0-9+/=]+)\s*$') { continue }
    if ($chunks.Count -eq 0) { $total = [int]$Matches[2] }
    if ([int]$Matches[1] -ne $chunks.Count + 1 -or [int]$Matches[2] -ne $total) {
        throw 'Snapshot chunks are missing, duplicated, or out of order.'
    }
    $chunks.Add($Matches[3])
}
if ($total -eq 0 -or $chunks.Count -ne $total) { throw 'Incomplete snapshot. Export all result rows from SSMS.' }
$bytes = [Convert]::FromBase64String(($chunks -join ''))
$json = [Text.Encoding]::Unicode.GetString($bytes)
$snapshot = ConvertFrom-Json -InputObject $json
if ($snapshot.sourceDatabase -ne 'amos' -or !$snapshot.channels) {
    throw 'Expected a channel snapshot from amos.'
}
$output = Join-Path $PSScriptRoot 'AMSResolver_snapshot.local.js'
[IO.File]::WriteAllText($output, "globalThis.amsResolverLocalSnapshot = $json;", [Text.UTF8Encoding]::new($false))
Write-Output ("Snapshot created: {0}. Channels: {1}." -f $output, $snapshot.channels.Count)
