<div align="center">
  <img src="media/logo.svg" alt="my-gpx-activities logo" width="140" />


<h1 align="center">My GPX Activities</h1>

[![CI](https://github.com/fboucher/my-gpx-activities/actions/workflows/ci.yml/badge.svg)](https://github.com/fboucher/my-gpx-activities/actions/workflows/ci.yml)
[![Docker](https://github.com/fboucher/my-gpx-activities/actions/workflows/docker-publish.yml/badge.svg)](https://github.com/fboucher/my-gpx-activities/actions/workflows/docker-publish.yml)
[![Docker Beta](https://github.com/fboucher/my-gpx-activities/actions/workflows/docker-beta.yml/badge.svg)](https://github.com/fboucher/my-gpx-activities/actions/workflows/docker-beta.yml)
[![Docker Hub](https://img.shields.io/docker/pulls/fboucher/my-gpx-activities-api?label=Docker%20Hub)](https://hub.docker.com/r/fboucher/my-gpx-activities-api)

![.NET](https://img.shields.io/badge/10.0-512BD4?logo=dotnet&logoColor=white) ![PostgreSQL](https://img.shields.io/badge/PostgreSQL-16-4169E1?logo=postgresql&logoColor=white) ![MudBlazor](https://img.shields.io/badge/MudBlazor-UI-594AE2) ![Aspire](https://img.shields.io/badge/Aspire-17.0.0-512BD4?logo=dotnet&logoColor=white) [![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

</div>

A .NET 10 Aspire application for managing personal GPX files. Upload, view, and analyze GPS activity data with interactive maps.

> **Note:** This project was built with heavy AI assistance. The author knows how to code but embraced AI-assisted development throughout. The code is production-ready and follows modern .NET best practices.


## Features

- Upload GPX files for GPS activities
- Quick-log activities without GPS from My Activities (start time is entered in UTC)
- View activity details and analytics  
- Interactive maps showing routes
- Heart rate and cadence data support with FIT file merging
- Training Hub (`/training`): weekly rhythm goals with a Mon–Sun strip, weight trend with an optional target line, resting HR/HRV and sleep trends, and Intervals.icu sync
- Database persistence with PostgreSQL

## Screenshots

| Home | Activities |
|:---:|:---:|
| ![Home](screenshots/home.png) | ![Activities](screenshots/activities.png) |

| Activity Detail | Statistics |
|:---:|:---:|
| ![Activity Detail](screenshots/activity-detail.png) | ![Statistics](screenshots/statistics.png) |

| Heat Map | Import |
|:---:|:---:|
| ![Heat Map](screenshots/heatmap.png) | ![Import](screenshots/import.png) |

| Merge |
|:---:|
| ![Merge](screenshots/merge.png) |

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Docker Desktop](https://www.docker.com/products/docker-desktop/) (required for the PostgreSQL database)


## Configuration

With Docker Compose, all settings live in `docker-compose/.env` (copy it from [`docker-compose/.env.example`](docker-compose/.env.example); `.env` is gitignored).

| `.env` variable | Container setting | Purpose |
|---|---|---|
| `APP_VERSION` | image tag | Docker Hub image version (default `latest`) |
| `WEB_PORT`, `API_PORT` | published ports | Host ports for the web UI (8081) and API (8080) |
| `POSTGRES_DB`, `POSTGRES_USER`, `POSTGRES_PASSWORD` | `ConnectionStrings__gpxactivities` | PostgreSQL database and credentials |
| `INTERVALS_ICU_ATHLETE_ID`, `INTERVALS_ICU_API_KEY` | `IntervalsIcu__AthleteId`, `IntervalsIcu__ApiKey` | Optional Intervals.icu sync |
| `INTERVALS_ICU_SYNC_INTERVAL_HOURS` | `IntervalsIcu__SyncIntervalHours` | Hours between background syncs (default 6) |

Running from source (`dotnet run` with the Aspire AppHost) does not read `.env`; use user secrets as described below.

### Intervals.icu

Intervals.icu sync is optional. The API reads settings from
`my-gpx-activities.ApiService/appsettings.json`; its `IntervalsIcu` section has
blank `AthleteId` and `ApiKey` placeholders and a six-hour `SyncIntervalHours`
default. Do not put a real API key in `appsettings.json` or commit it.

When running from source, store credentials as .NET user secrets from the repository root:

```powershell
dotnet user-secrets init --project my-gpx-activities\my-gpx-activities.ApiService
dotnet user-secrets set "IntervalsIcu:AthleteId" "<your-athlete-id>" --project my-gpx-activities\my-gpx-activities.ApiService
dotnet user-secrets set "IntervalsIcu:ApiKey" "<your-api-key>" --project my-gpx-activities\my-gpx-activities.ApiService
```

Alternatively, set `IntervalsIcu__AthleteId`, `IntervalsIcu__ApiKey`, and
optionally `IntervalsIcu__SyncIntervalHours` as environment variables (Docker
uses the same double-underscore names). With credentials configured, background
sync runs immediately and then at the configured interval. It initially syncs
30 days and then rechecks the previous seven days for late-arriving data.

## Getting Started

### Docker Compose (recommended)

Pre-built images are published to Docker Hub on every release. Run the full stack without a local .NET install:

```bash
git clone https://github.com/fboucher/my-gpx-activities
cd my-gpx-activities/docker-compose
cp .env.example .env     # edit .env: database password, optional Intervals.icu credentials, ports
docker compose up -d
```

Web UI: **http://localhost:8081** | API: **http://localhost:8080** (change with `WEB_PORT` / `API_PORT` in `.env`).

Files: [`docker-compose/compose.yaml`](docker-compose/compose.yaml) and [`docker-compose/.env.example`](docker-compose/.env.example). Set `APP_VERSION` in `.env` to a release tag (e.g., `0.5.0`) for reproducible deployments.

### Running from source

Requires the .NET 10 SDK and Docker (for PostgreSQL).

```bash
# Clone and run
git clone https://github.com/fboucher/my-gpx-activities
cd my-gpx-activities

# Run the full application with Aspire (includes PostgreSQL)
dotnet run --project my-gpx-activities.AppHost
```

The application will be available at:
- **Web UI:** https://localhost:15888 (or similar)
- **API:** https://localhost:15889 (or similar)
- **pgAdmin:** https://localhost:15890 (or similar)

> 💡 **API documentation** (Swagger UI) is available at the API service URL + `/swagger` when running in development mode.


## Development

This project uses:
- **.NET 10** with Aspire for orchestration
- **Blazor Server** + **MudBlazor** for the UI
- **PostgreSQL** for persistence
- **NUnit** for testing

See [AGENTS.md](AGENTS.md) for:
- Build, lint, and test commands
- Code style and naming conventions  
- Architecture patterns and best practices
- Team structure and responsibilities

## Roadmap

The best place to see what's planned, in progress, or up for discussion is the [issue tracker](../../issues). Feel free to open an issue if you have a feature request or idea — contributions are always welcome.

## Contributing

We welcome contributions! Please see [CONTRIBUTING.md](CONTRIBUTING.md) for:
- How to fork and branch
- Pull request process
- Code review expectations
- Code style guidelines

Read [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) for community guidelines.

## License

This project is licensed under the MIT License — see [LICENSE](LICENSE) for details.
