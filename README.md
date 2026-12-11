# .ei

**.ei** (Pontuei) centralizes the tracking of loyalty-program points (Livelo, Esfera, Dotz, Smiles, Azul, among others).

Each purchase is registered as a transaction tied to a program, with the number of days the program has to credit the points. When that deadline passes without the points arriving, the transaction becomes **late** and the user is warned in the app, by e-mail and by push notification.

## Projects

| Folder            | What it is                                               |
| ----------------- | -------------------------------------------------------- |
| `Pontuei.Api/`    | ASP.NET Core Web API (.NET 10)                           |
| `Pontuei.App/`    | .NET MAUI app (Android first)                            |
| `Pontuei.Shared/` | DTOs, enums and validation shared by the API and the app |
| `database/`       | PostgreSQL baseline scripts, migrations and the DB image |
| `caddy/`          | Reverse proxy (HTTPS) used in production                 |

## Technologies

- **API:** C# / ASP.NET Core, Entity Framework Core (Npgsql) on top of a plain-SQL schema (no EF migrations)
- **Database:** PostgreSQL 17
- **Storage:** SeaweedFS (S3-compatible) for receipts; program logos are static assets served by the API
- **Images:** SkiaSharp (WebP conversion, EXIF orientation, downscaling)
- **Auth:** JWT access tokens + server-side refresh tokens, Google Sign-In via Firebase
- **Notifications:** e-mail (SMTP) and push (Firebase Cloud Messaging)
- **Observability:** Serilog + Seq
- **Infrastructure:** Docker Compose, Caddy, GitHub Actions (GHCR + SSH deploy, Firebase App Distribution)

## Prerequisites

- [.NET SDK 10](https://dotnet.microsoft.com/download)
- [Docker Desktop](https://www.docker.com/products/docker-desktop)
- For the app: the MAUI workload (`dotnet workload install maui-android`)

## Running locally

```bash
git clone https://github.com/JoaoLubaw/.ei.git
cd .ei
cp .env.example .env      # fill in the secrets; each variable is documented in the file
docker compose up -d --build
```

The API listens on `http://localhost:5000` (Swagger UI at the root in the `Development` environment, health check at `/health`). Pending database migrations are applied automatically on every `docker compose up`.

To build the Android app, copy `Pontuei.App/appsettings.Template.json` to `Pontuei.App/appsettings.Local.json`, fill it in, and run:

```bash
dotnet build Pontuei.App/Pontuei.App.csproj -f net10.0-android
```

## Database changes

The scripts in `database/scripts/` are the baseline and only run on an empty volume. Schema changes go to `database/migrations/` and are applied automatically — see [database/migrations/README.md](database/migrations/README.md).

