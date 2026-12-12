param([string]$Psql = "psql")
$ErrorActionPreference = 'Stop'
if (!$env:PGDATABASE -or !$env:PGUSER -or !$env:PGHOST) {
    throw 'Set PGHOST, PGPORT (if needed), PGUSER and PGDATABASE for the CRM database.'
}
$root = Split-Path -Parent $PSScriptRoot
$rollbackPreference = $env:PGCLIENTENCODING
$env:PGCLIENTENCODING = 'UTF8'
try {
    $hasMigrationTable = & $Psql -X -Atq -v ON_ERROR_STOP=1 -c "SELECT to_regclass('public.schema_migrations') IS NOT NULL"
    if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect migration history.' }
    $versions = @()
    if ($hasMigrationTable -eq 't') {
        $versions = @(& $Psql -X -Atq -v ON_ERROR_STOP=1 -c 'SELECT version FROM schema_migrations ORDER BY version')
        if ($LASTEXITCODE -ne 0) { throw 'Cannot read migration history.' }
    }
    foreach ($file in (Get-ChildItem (Join-Path $root 'migrations') -Filter '*.sql' | Sort-Object Name)) {
        $version = [int]($file.BaseName.Split('_')[0])
        if ($versions -contains [string]$version) { continue }
        & $Psql -X -v ON_ERROR_STOP=1 -f $file.FullName
        if ($LASTEXITCODE -ne 0) { throw "Migration $version failed." }
    }
} finally {
    $env:PGCLIENTENCODING = $rollbackPreference
}
