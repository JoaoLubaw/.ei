# Schema migrations

**`public.db_version` is the source of truth** for the schema version.

- The **baseline** (`database/scripts/P*.sql`) always describes the **latest** schema and inserts every
  version into `db_version` (`P04_001_general_inserts.sql`). A fresh database is therefore created
  directly at the latest version, and the migrator has nothing to do. The baseline only runs when the
  Postgres volume is created (it `DROP`s and recreates tables — never run it against a database with data).
- **Migrations** (`migrate_<from>_to_<to>.sql`, here) bring _existing_ databases up to date.

## Adding a schema change — always both places, in the same commit

1. **Migration** — new file `migrate_<from>_to_<to>.sql` (copy the latest one as a template):
    1. `CALL check_my_db_version('<from>');` — aborts if the database isn't at `<from>`;
    2. the change (DDL/DML);
    3. `INSERT INTO public.db_version (version_number, version_notes) VALUES ('<to>', '...');`
2. **Baseline** — apply the same change to the `database/scripts` files (e.g. the table's `P03_*` script)
   and add the `('<to>', '...')` row to the `db_version` insert in `P04_001_general_inserts.sql`.
3. **Entity** — keep the matching C# model in `Pontuei.Api/Models/` in sync.

Never edit a migration that was already applied anywhere; add a new one.

## How it runs

`database/migrations/auto-migrator.sh` runs as the one-shot `pontuei-db-migrate` service on every `docker compose up`
when `AUTO_MIGRATE=true` (set in `.env`). It reads the current version, applies the file whose `<from>`
matches, checks that `db_version` moved to `<to>`, and repeats until no file matches. Each file runs in a
single transaction, so a failing migration leaves the database untouched. The API only starts after the
migrator exits successfully.

```bash
docker compose up -d          # applies whatever is pending, then starts the API
docker logs pontuei-db-migrate
```

The current version is also exposed by the API at `GET /metadata/versions`.

