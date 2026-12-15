# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project overview

**.ei** ("Pontuei") is a personal, full-stack .NET application for tracking loyalty-program points (Livelo, Esfera, Dotz, Smiles, Azul, etc.). Users register purchases as "transactions" tied to a loyalty program, and the system tracks the deadline by which points should be credited, warning the user (via email + push) when a transaction becomes overdue/late.

The repo has three .NET projects (no `.sln` file — each `.csproj` is built directly):

- **`Pontuei.Api/`** — ASP.NET Core Web API backend (net10.0).
- **`Pontuei.App/`** — .NET MAUI client, **Android only** (`net10.0-android`; Firebase Auth/Messaging and the Google sign-in flow are Android-specific).
- **`Pontuei.Shared/`** — class library referenced by both `Api` and `App`: DTOs (`Dtos/Objects`, `Dtos/Requests`, `Dtos/Responses`), `Enums`, and shared validation helpers (`Commons/ValidationUtils.cs`). This is the contract between client and server — request/response DTOs live here, not duplicated per project.

Supporting infra lives alongside the code: `database/` (raw SQL baseline + migrations, no EF migrations), `caddy/` (reverse proxy config for prod), `docker-compose.yml` / `docker-compose.prod.yml`, and `assets/` (loyalty program logos, brand assets — mounted read-only into the API container and served by the API at `/static/logos`).

## Commands

There is no test project in this repository — do not invent `dotnet test` targets.

### API (`Pontuei.Api`)

```bash
dotnet restore Pontuei.Api/Pontuei.Api.csproj
dotnet build Pontuei.Api/Pontuei.Api.csproj
dotnet run --project Pontuei.Api/Pontuei.Api.csproj
```

The API expects Postgres, Redis, and an S3-compatible storage (SeaweedFS) to be reachable (see `appsettings.json` for local defaults: `localhost:5432`/`localhost:6379`/`localhost:8333`) and requires `FIREBASE_CREDENTIALS_BASE64` to be set at startup (`Program.cs` throws and fails startup otherwise). Easiest local path is via Docker Compose (below) rather than running the API bare.

### Full stack via Docker Compose

```bash
cp .env.example .env   # fill in secrets — see comments in the file for what each var does
docker compose up -d --build
```

Brings up `pontuei-api` (port 5000), `pontuei-db` (Postgres 17, port 5432), `pontuei-db-migrate` (one-shot: walks `db_version` through the pending migrations when `AUTO_MIGRATE=true`; the API waits for it), `pontuei-redis`, `pontuei-storage` (SeaweedFS, S3 API on port 8333 — MinIO no longer publishes community images), and `pontuei-seq` (structured log viewer, port 5341). The `pontuei-app-builder` service is behind the `build-only` profile. `docker-compose.prod.yml` overlays production-only settings: pulls a prebuilt image from GHCR, adds the `pontuei-caddy` reverse proxy, disables the local app-builder service, and **un-publishes every internal port** (API, Postgres, Redis, MinIO S3, Seq are only reachable through Caddy / the Docker network; The API exposes `GET /health`.

Outside Development the API refuses to start if `JWT:Secret` is missing, shorter than 32 bytes, or the sample value from `appsettings.json`. The admin user is seeded only when `ADMIN_EMAIL`/`ADMIN_PASSWORD` are set and the password meets the password policy.

### Database schema

Schema is **not** managed via EF Core migrations (there is no `Migrations/` folder, despite `Microsoft.EntityFrameworkCore.Design` being referenced). It's plain SQL. The **baseline** is applied in order by `database/setup.sh` against the `database/scripts/` files — only when the Postgres volume is created (the scripts `DROP` and recreate tables; never run them against a database with data). The baseline always describes the **latest** schema and inserts every version into `db_version`, so a fresh database is born at the latest version. Files are named so `ls`/glob ordering gives the correct execution order:

- `P01_*` — base setup (run as the Postgres superuser)
- `P02_*` — functions (run as the `pontuei` app user)
- `P03_0NN_table_*.sql` — one file per table, numbered in dependency order (db_version → configuration → user → user_session → verification_code → loyalty_program → user_loyalty_program → transaction → transaction_media → notification)
- `P04_*` — seed/general inserts

To change the schema, do all three in the same change: (1) add a migration `database/migrations/migrate_<from>_to_<to>.sql` for existing databases (never edit an applied migration), (2) apply the same change to the baseline scripts and add the version row to the `db_version` insert in `P04_001_general_inserts.sql`, (3) keep the matching C# entity in `Pontuei.Api/Models/` in sync by hand. `public.db_version` is the source of truth; each migration calls `check_my_db_version('<from>')`, applies the change and inserts `<to>` into `db_version`. `database/migrations/auto-migrator.sh` runs as the one-shot `pontuei-db-migrate` service (image `postgres:17`, migrations mounted read-only) on every `docker compose up` when `AUTO_MIGRATE=true`, walking the chain from the current version, one transaction per file; the API starts only after it succeeds. See `database/migrations/README.md`. All date-times are `timestamptz` (since 1.0.1); date-only fields are `date`.

### MAUI app (`Pontuei.App`)

Requires the `maui-android` workload (`dotnet workload install maui-android`) and pins the SDK via `Pontuei.App/global.json` (10.0.0). Two gitignored files are needed: `appsettings.Local.json` (loaded at runtime by `AppConfig.Initialize()`; must define `Api:BaseUrl`, `Storage:BaseUrl`, `Google:WebClientId` — see `appsettings.Template.json`) and `google-services.json` (Firebase config, `GoogleServicesJson` build item; its `package_name` must equal the `ApplicationId`, `com.pontuei.app`). No Firebase ids or keys belong in source code.

Local HTTP: release builds only allow HTTPS; `network_security_config.xml` permits plain HTTP just for `10.0.2.2` (emulator → host) and `localhost` (physical phone with `adb reverse tcp:5000 tcp:5000` and `adb reverse tcp:8333 tcp:8333`). `STORAGE_PUBLIC_ENDPOINT` must be one of those hosts locally, or media URLs won't load.

```bash
dotnet build Pontuei.App/Pontuei.App.csproj -f net10.0-android
```

CI builds the Android app inside Docker (`Pontuei.App/Build/Android/Dockerfile`): it installs `maui-android`, writes `appsettings.Local.json`/`google-services.json` from build args, installs the Android SDK (`-t:InstallAndroidDependencies`, cached before the source is copied) and publishes Release (`AndroidPackageFormats=aab;apk`). Its `export` stage contains only `com.pontuei.app-Signed.aab` and `com.pontuei.app-Signed.apk` (`docker build --target export --output type=local,dest=dist/app ...`) — see `.github/workflows/app-distribute.yml`. The `pontuei-app-builder` compose service (`build-only` profile, `runner` target) does the same locally (`docker compose --profile build-only run --rm pontuei-app-builder`, output in `./dist/app`).

### CI/CD

- `.github/workflows/release.yml` — **the production path**, on a version tag (`git tag v1.2.3 && git push origin v1.2.3`; the tag must equal `ApplicationDisplayVersion` in `Pontuei.App.csproj`, checked first). Builds the API image (`v1.2.3`, `sha-…`, `latest`), copies `docker-compose*.yml`, `caddy/Caddyfile`, `database/` and `assets/` to the server (`.env.production` stays there), runs `pontuei-db-migrate` with `AUTO_MIGRATE=true` (a failed migration stops the deploy before the API changes), brings the whole stack up with `up -d --remove-orphans` (creates missing services, recreates the API with the new image, drops removed ones) and recreates `pontuei-caddy`; builds the signed Android app via `app-distribute.yml` and creates the GitHub release with the `.aab` and `.apk`.
- `.github/workflows/app-distribute.yml` — reusable (called by the release) or run by hand: builds the Android app in Docker (`Pontuei.App/Build/Android/Dockerfile`, Release = `.aab` for the Play Store + `.apk`), signed with the **upload key** (secrets `ANDROID_KEYSTORE_BASE64`, `ANDROID_KEYSTORE_PASSWORD`, `ANDROID_KEY_ALIAS`, `ANDROID_KEY_PASSWORD`, passed as BuildKit secrets, never in an image layer), keeps both as the `pontuei-android` artifact and sends the APK to Firebase App Distribution. Without the keystore (local Docker builds) it signs with the debug key. App version: `ApplicationDisplayVersion` (semver, bumped by hand per release); the build number (`ApplicationVersion`, Android versionCode) is the UTC build time as `yyDDDHHMM` (`APP_BUILD_NUMBER` build arg, 1 locally), so it only grows across workflows; never the GitHub run number, which restarts per workflow and would make Play reject the bundle.
- `.github/workflows/api-deploy.yml` — on push to `main`/`develop` touching the API: only builds/pushes the API image (branch + `sha-` tags) as a build check. It no longer deploys; there is a single server and the containers have fixed names.

## Architecture

### Request flow (API)

`Controller → Service → Repository (+ UnitOfWork) → PontueiDbContext (EF Core / Npgsql)`. This layering is consistent across all features (Auth, User, LoyaltyProgram, Transaction, Notification):

- **Controllers** (`Controllers/`) are thin: extract the caller's identity via `PontueiControllerBase.CurrentUserId()` (reads the JWT `NameIdentifier`/`sub` claim), call the matching service, and convert the result with `ToActionResult` / `ToNoContentResult`. Unhandled exceptions go through `HandleException`, which maps exception types to an `InternalResultCode` (see below). Admin-only endpoints check `UserIsAdmin` in the service (e.g. `ConfigurationController`, the test-notification endpoint).
- **Services** (`Services/` + `Interfaces/Services/`) hold business logic and return `ApiResult<T>` (`Pontuei.Shared.Dtos.Objects`), a tuple of `InternalResultCode`, `HttpStatusCode`, and payload — this is the standard result type end-to-end, not exceptions, for expected failure cases (validation errors, not-found, auth failures, etc.).
- **Repositories** (`Repositories/` + `Interfaces/Repositories/`) wrap `PontueiDbContext` queries; all inherit `BaseRepository` for the shared `_dbContext` field. `IUnitOfWork.CommitAsync()` (`Data/UnitOfWork.cs`) is the single place `SaveChangesAsync` is called from application code, so repositories mutate tracked entities without saving, and services commit once at the end of a use case. **Use `EnsureTracked(entity)`, never `_dbContext.Attach(...)`**: `Attach` on an entity already in the `Added` state flips it to `Unchanged`, turning the pending INSERT into an UPDATE of a missing row (`DbUpdateConcurrencyException`).
- All DI registrations (repositories, services, JWT, rate limiting, Swagger, Serilog, background job) happen in `Program.cs` — there is no separate `Startup.cs`.

### Error handling contract

`InternalResultCode` (`Pontuei.Shared/Dtos/Objects/ApiResult.cs`) is the single enum of domain error codes returned to clients (grouped by range: 1xxx auth, 2xxx validation, 3xxx entity, 8xxx system). `ErrorMessages.Get(code)` (`Pontuei.Api/Commons/ErrorMessages.cs`) maps codes to user-facing messages. When adding a new failure case, add the code to this enum and a message in `ErrorMessages`, then return it via `ApiResult` from the service — don't throw for expected/validatable failures. Reserve HTTP 401 for "not authenticated / session expired": the app answers a 401 on an authenticated route by refreshing the token and, if that fails, logging the user out. Wrong codes/passwords on authenticated routes are 400.

### Mapping

Mapster (`Pontuei.Api/Commons/MapsterConfig.cs`) is configured once at startup (`MapsterConfig.RegisterMappings()` in `Program.cs`) with explicit `TypeAdapterConfig<TSource, TDest>` entries for entity → DTO conversions that need custom projections (e.g. `UserLoyaltyProgram → UserLoyaltyProgramDto` also maps the nested `LoyaltyProgram`). Add new entity/DTO pairs here rather than mapping ad hoc in services.

### Entities

All entities inherit `BaseEntity` (`Models/BaseEntity.cs`): audit columns (`row_creation_user/time`, `row_update_user/time`) and a soft-delete flag (`row_is_deleted`). `PontueiDbContext.SaveChanges[Async]` overrides auto-populate the timestamp columns on add/update — don't set `CreationTime`/`UpdateTime` manually in normal code paths (the overdue job is a rare exception where it patches specific tracked properties directly via `ChangeTracker`). Soft-deletes are enforced by convention (query with `!IsDeleted`), not by a global EF query filter — check existing repository queries for the pattern when adding new ones.

### Core domain model

- **`LoyaltyProgram`** — a catalog entry (Livelo, Esfera, Dotz, ...); logos are static files in `assets/LoyaltyPrograms/`, served by the API at `/static/logos/{file}` (`Commons/LoyaltyProgramLogos.cs`); `Seeders/LoyaltyProgramLogoSeeder.cs` points programs without a logo (or with a legacy storage URL) to them.
- **`UserLoyaltyProgram`** — join entity between a user and a program, carrying `UserLoyaltyProgramDisplayOrder` (drives the reorderable program list in the app, `ReorderProgramsPage`).
- **`Transaction`** — a purchase tied to a user + program. Key computed logic lives on the entity itself (`Models/Transaction.cs`): `Deadline = (TransactionItemReceiptDate ?? TransactionPurchaseDate) + TransactionReceiptDeadlineDays` (`Transaction.ComputeDeadline`, reused by the repository and the job), and `IsOverdue` when `Late`, or `Pending` and past that deadline. "Today" is always Brasília time (`Commons/BrazilTime.cs`), never UTC. Pending and Late are the "open" statuses: both are editable, both appear on the home dashboard (late ones with a red border in the app), and edits re-evaluate Pending↔Late against the new deadline. This is the "when should my points fall/expire" feature the app is built around.
- **`OverdueTransactionJob`** (`Jobs/OverdueTransactionJob.cs`), driven by `OverdueTransactionHostedService` (daily, at the `notification_time` configuration, Brasília), flips `Pending` transactions past their deadline to `Late` and writes a `Notification` — **committed first** — then best-effort sends email/push (failures are logged, never retried by re-running the status change), clears push tokens FCM reports as invalid (`IPushNotificationService.SendAsync` returns `false`), and purges sessions/verification codes older than 30 days. Right after it, on the same schedule, `MediaRetentionJob` applies the receipt retention (`Commons/MediaRetention.cs`): receipts of closed transactions are kept 60 days after Received / 180 after Disputed, counted from `transaction_closed_at` (set by the server when the status closes; the user-picked status date may be backdated). It notifies 7 days before (in-app notification linked to the transaction + push), never deletes with less than 7 days of notice, then removes the media rows and sets `transaction_media_purged_at` (committed first), and deletes the files best effort. Closed transactions accept no new media. The public privacy policy and terms (Portfolio repo, `projetos/pontuei/privacidade` and `/termos`) state these periods: change both together and bump `Commons/LegalTexts.CurrentTermsVersion` with the published version.
- **`TransactionMedia`** — receipt/attachment files for a transaction, stored via `IStorageService` (`Services/S3StorageService.cs`, singleton; core S3 only — bucket create, put, delete, pre-signed GET — so the server can be swapped). Uploads go through the service, after the ownership check; the type is detected from content (`Commons/MediaFileInspector.cs`: images or PDFs; max 10 MB/file, 6 per transaction). Images are processed with SkiaSharp (`Commons/ImageProcessor.cs`): EXIF orientation applied, downscaled to 2560 px, re-encoded as WebP (also strips metadata such as GPS). The app already does the same on the device when a photo is picked (`Platforms/Android/UploadImagePreparer.cs`: EXIF rotation, 2560 px, JPEG), so uploads are small and HEIC/HEIF photos (which Skia can't decode on Linux) arrive as JPEG; PDFs are sent as they are. `PUT .../media` is a sync: form fields `keepMediaIds` (existing media to keep, in order) + `files` (new ones); anything not kept is removed, including its file. Media URLs are returned as pre-signed URLs generated for `Storage:PublicEndpoint` (`STORAGE_PUBLIC_ENDPOINT`, scheme included), since the signature covers the host; logo URLs are returned as `/static/logos/...` paths that the app resolves against its API base URL (`AppConstants.ResolveStorageUrl`).
- **`Notification`** — persisted in-app notifications, separate from the push/email side-channels.

### Client (`Pontuei.App`)

- `Services/Api/ApiClient.cs` is the single HTTP wrapper: attaches the bearer token (skipped only for the anonymous auth routes listed in `AnonymousAuthRoutes` — login, register, refresh, logout, forgot/verify-reset-code/reset-password; authenticated ones like `auth/verify-email`, `auth/change-password` and `auth/sessions/{id}/push-token` do get it). On `401` it refreshes **once for all concurrent requests** (`SemaphoreSlim`; the API rotates refresh tokens, so parallel refreshes would log the user out), retries the request, and if refresh fails logs out and goes to `//auth`. Errors show a toast unless `suppressToast` is set. `BuildQueryString` flattens nested objects to `Filters.X=...` with invariant culture (dates `yyyy-MM-dd`), matching the API's `[FromQuery]` binding.
- `Services/AuthService.cs` (static) holds the session (access/refresh token, user id, session id) in `SecureStorage` and registers the device's FCM token with the session (`RegisterPushTokenAsync`): after login/registration/Google sign-in (asking the Android 13+ notification permission), on app start when already logged in, and on `TokenChanged` (`App.xaml.cs`). Push notifications use the `pontuei_default_channel` channel (`MainActivity`, manifest meta-data); Firebase is initialized by Plugin.Firebase from `google-services.json`.
- Navigation data between pages goes through Shell query parameters; pages that edit data passed by reference (e.g. `TransactionMediaPage`) work on a copy so "Cancelar" discards changes. Feature-specific services (`AuthApiService`, `UserApiService`, `TransactionApiService`, `LoyaltyProgramsApiService`, `NotificationApiService`) sit on top of it and are the only things pages should call directly.
- Pages are registered as MAUI DI services in `MauiProgram.cs` and navigated via `Shell` routes (see `AppShell.xaml`).
- Config (API base URL, storage base URL, Google client ID) is not compiled in; it's read at runtime from `appsettings.Local.json` (gitignored) by `AppConfig`, generated per-environment at CI build time or copied locally from `appsettings.Template.json`.

### Auth

JWT bearer auth (`Program.cs`), with refresh tokens tracked server-side (SHA-256 hashed) in `UserSession` (revocable, tied to push notification tokens per device — see how `OverdueTransactionJob` looks up active sessions for push targets). Refresh rotates the session and keeps its lifetime class (1 day, or 30 days with "remember me"); logout is anonymous and authenticated by the refresh token itself (`{ "refreshToken": ... }`). Password reset: forgot-password (generic answer, 60 s cooldown) → verify-reset-code (6 digits, 5 attempts) → reset-password, which only accepts the single-use token issued by step 2 (`AUTHORIZED_RESET` payload). Account deletion (`UserService.DeleteAccountAsync`) anonymizes the user row (soft delete: e-mail/Google id/name/phone/password, so the e-mail can be reused), **permanently removes** the user's transactions, media and notifications in the same commit, soft-deletes their programs, revokes every session, then deletes the receipt files from storage — the public privacy policy and account-deletion page (`AppConstants.PrivacyPolicyUrl` / `AccountDeletionUrl`, on joaolubawaski.com.br/projetos/pontuei) promise exactly this, so keep them in sync. Redis is registered as the distributed cache but nothing stores tokens in it. `UseForwardedHeaders` runs first in the pipeline so rate limiting and session IPs see the client IP behind Caddy. Google Sign-In is supported client-side via Firebase Auth (`Plugin.Firebase.Auth` in the MAUI app) and Firebase Admin SDK server-side for push messaging (FCM) — both require `FIREBASE_CREDENTIALS_BASE64` server-side and `GOOGLE_SERVICES_BASE64`/`MAUI_GOOGLE_WEB_CLIENT_ID` client-side.

### Conventions

- Line endings are LF for every text file (`.gitattributes`); shell scripts and SQL run inside Linux containers and break with CRLF.
