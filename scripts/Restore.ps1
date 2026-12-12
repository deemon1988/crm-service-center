param(
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][string]$Identity,
    [Parameter(Mandatory)][string]$PrivateTemporaryDirectory,
    [string]$PgRestore = "pg_restore",
    [string]$Psql = "psql",
    [string]$Age = "age"
)
$ErrorActionPreference = 'Stop'
if (!$env:PGDATABASE -or !$env:PGUSER -or !$env:PGHOST) { throw 'Set explicit PostgreSQL connection variables for a clean database.' }
$tables = & $Psql -X -Atq -v ON_ERROR_STOP=1 -c "SELECT count(*) FROM pg_tables WHERE schemaname NOT IN ('pg_catalog','information_schema')"
if ($LASTEXITCODE -ne 0 -or "$tables" -ne '0') { throw 'Target must be a reachable, empty database.' }
$scratch = (Resolve-Path -LiteralPath $PrivateTemporaryDirectory).Path
$dump = Join-Path $scratch ("crm-restore-"+[guid]::NewGuid()+".dump")
try {
    & $Age --decrypt --identity $Identity --output $dump $Archive
    if ($LASTEXITCODE -ne 0) { throw 'age decryption failed.' }
    & $PgRestore --dbname=$env:PGDATABASE --exit-on-error --single-transaction --no-owner --no-acl $dump
    if ($LASTEXITCODE -ne 0) { throw 'pg_restore failed.' }
    & $Psql -X -v ON_ERROR_STOP=1 -c 'SELECT max(version) AS migration FROM schema_migrations'
    if ($LASTEXITCODE -ne 0) { throw 'Restored schema check failed.' }
} finally {
    if (Test-Path -LiteralPath $dump) { Remove-Item -LiteralPath $dump }
}
