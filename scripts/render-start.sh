#!/bin/sh
set -eu

: "${DATABASE_URL:?DATABASE_URL must be set to the Render Postgres connection string}"

if [ "$(psql "$DATABASE_URL" -XAtq -c "SELECT to_regclass('public.schema_migrations') IS NOT NULL")" != "t" ]; then
    psql "$DATABASE_URL" -X -v ON_ERROR_STOP=1 -f /app/migrations/001_initial.sql
fi

for migration in /app/migrations/00[2-9]_*.sql; do
    [ -f "$migration" ] || continue
    version=${migration##*/}
    version=${version%%_*}
    applied=$(psql "$DATABASE_URL" -XAtq -v version="$version" -c 'SELECT EXISTS (SELECT 1 FROM schema_migrations WHERE version = :version)')
    if [ "$applied" != "t" ]; then
        psql "$DATABASE_URL" -X -v ON_ERROR_STOP=1 -f "$migration"
    fi
done

export ASPNETCORE_URLS="http://0.0.0.0:${PORT:-10000}"
exec dotnet /app/Crm.dll
