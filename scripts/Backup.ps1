param(
    [Parameter(Mandatory)][string]$Destination,
    [Parameter(Mandatory)][string]$Recipient,
    [Parameter(Mandatory)][string]$PrivateTemporaryDirectory,
    [string]$PgDump = "pg_dump",
    [string]$Age = "age"
)
$ErrorActionPreference = 'Stop'
if (!$env:PGDATABASE -or !$env:PGUSER -or !$env:PGHOST) { throw 'Set explicit PostgreSQL connection variables.' }
$destinationDir = (Resolve-Path -LiteralPath $Destination).Path
$scratchDir = (Resolve-Path -LiteralPath $PrivateTemporaryDirectory).Path
if ($destinationDir -eq $scratchDir) { throw 'Use an independently managed destination and private scratch directory.' }
$stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssZ')
$dump = Join-Path $scratchDir ("crm-"+[guid]::NewGuid()+".dump")
$encrypted = Join-Path $destinationDir ("crm-"+$stamp+".dump.age")
$pending = $encrypted + "." + [guid]::NewGuid() + ".partial"
try {
    & $PgDump --format=custom --no-owner --no-acl --file=$dump
    if ($LASTEXITCODE -ne 0) { throw 'pg_dump failed.' }
    & $Age --recipient $Recipient --output $pending $dump
    if ($LASTEXITCODE -ne 0) { throw 'age encryption failed.' }
    [System.IO.File]::Move($pending,$encrypted)
    Get-FileHash -LiteralPath $encrypted -Algorithm SHA256
} finally {
    if (Test-Path -LiteralPath $dump) { Remove-Item -LiteralPath $dump }
    if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending }
}
