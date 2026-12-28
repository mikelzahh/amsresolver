param(
    [int]$Port = 8765,
    [switch]$TrustSqlServerCertificate
)

$ErrorActionPreference = 'Stop'
$python = Join-Path $env:USERPROFILE 'AppData\Local\Programs\Python\Python313\python.exe'
if (-not (Test-Path -LiteralPath $python)) {
    $python = (Get-Command python.exe -CommandType Application -ErrorAction Stop).Source
}

$launchArguments = @('-X', 'utf8', (Join-Path $PSScriptRoot 'AMSResolver_live.py'), '--port', $Port)
if ($TrustSqlServerCertificate) {
    $launchArguments += '--trust-server-certificate'
}
& $python @launchArguments
exit $LASTEXITCODE
