#!/bin/sh
# ------------------------------------------------------------------------------
# Version-chain database migrator.
#
# This script applies database migrations in a version-chain fashion.
# The database is expected to have a table `public.db_version` that tracks the current version.
# The migration files are expected to be named in the format:
#   migrate_<from_version>_to_<to_version>.sql  
#
# Runs as the one-shot `pontuei-db-migrate` compose service on every `docker compose up`
# (the API waits for it). Disabled unless AUTO_MIGRATE=true.
# ------------------------------------------------------------------------------
set -eu

: "${DB_HOST:?DB_HOST is not set}"
: "${DB_PORT:=5432}"
: "${DB_USER:?DB_USER is not set}"
: "${DB_PASSWORD:?DB_PASSWORD is not set}"
: "${DB_NAME:?DB_NAME is not set}"
: "${MIGRATIONS_DIR:=/migrations}"

if [ "${AUTO_MIGRATE:-false}" != "true" ]; then
    echo "AUTO_MIGRATE is not 'true' - skipping automatic migrations."
    exit 0
fi

export PGPASSWORD="$DB_PASSWORD"
psql_cmd="psql -h $DB_HOST -p $DB_PORT -U $DB_USER -d $DB_NAME"
version_query="SELECT version_number FROM public.db_version ORDER BY db_version_id DESC LIMIT 1;"

current_version=$($psql_cmd -tAc "$version_query")

if [ -z "$current_version" ]; then
    echo "Could not determine current database version. Aborting." >&2
    exit 1
fi

echo "Current database version: $current_version"

applied=0
while true; do
    next_file=""
    for f in "$MIGRATIONS_DIR"/migrate_*_to_*.sql; do
        [ -e "$f" ] || continue
        from_v=$(basename "$f" | sed -E 's/^migrate_(.+)_to_(.+)\.sql$/\1/')
        if [ "$from_v" = "$current_version" ]; then
            next_file="$f"
            break
        fi
    done

    if [ -z "$next_file" ]; then
        break
    fi

    to_v=$(basename "$next_file" | sed -E 's/^migrate_(.+)_to_(.+)\.sql$/\2/')
    echo "Applying migration: $current_version -> $to_v ($(basename "$next_file"))"
    $psql_cmd -v ON_ERROR_STOP=1 --single-transaction -f "$next_file"

    db_version_after=$($psql_cmd -tAc "$version_query")
    if [ "$db_version_after" != "$to_v" ]; then
        echo "Migration did not update db_version to $to_v (current: $db_version_after). Aborting." >&2
        exit 1
    fi

    current_version="$db_version_after"
    applied=$((applied + 1))
done

if [ "$applied" -eq 0 ]; then
    echo "Database already up to date (version $current_version)."
else
    echo "Applied $applied migration(s). Database is now at version $current_version."
fi
