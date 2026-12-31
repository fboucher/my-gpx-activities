<div align="center">
  <img src="media/logo.svg" alt="my-gpx-activities logo" width="140" />


<h1 align="center">My GPX Activities</h1>

[![CI](https://github.com/fboucher/my-gpx-activities/actions/workflows/ci.yml/badge.svg)](https://github.com/fboucher/my-gpx-activities/actions/workflows/ci.yml)
[![Docker](https://github.com/fboucher/my-gpx-activities/actions/workflows/docker-publish.yml/badge.svg)](https://github.com/fboucher/my-gpx-activities/actions/workflows/docker-publish.yml)
[![Docker Hub](https://img.shields.io/docker/pulls/fboucher/my-gpx-activities-api?label=Docker%20Hub)](https://hub.docker.com/r/fboucher/my-gpx-activities-api)

![.NET](https://img.shields.io/badge/10.0-512BD4?logo=dotnet&logoColor=white) ![PostgreSQL](https://img.shields.io/badge/PostgreSQL-16-4169E1?logo=postgresql&logoColor=white) ![MudBlazor](https://img.shields.io/badge/MudBlazor-UI-594AE2) ![Aspire](https://img.shields.io/badge/Aspire-17.0.0-512BD4?logo=dotnet&logoColor=white) [![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

</div>

A self-hosted home for your GPS activities and training. Import GPX and FIT files, browse your routes on maps, and follow your weekly goals, weight, sleep and heart rate trends in one place.

## Features

- Import GPX and FIT files, or quick-log a workout that has no GPS track
- Activity details with route map, elevation, speed, heart rate and cadence
- Merge activities, and combine GPX tracks with FIT heart rate and cadence data
- Weather conditions and personal records for each activity
- Heat map of all your outdoor routes
- Statistics: streaks, monthly activity, yearly recap and sport breakdown
- Training Hub: weekly goals from Monday to Sunday, weight trend with a target line, resting heart rate, HRV and sleep
- Optional [Intervals.icu](https://intervals.icu) sync for activities and wellness data

## Screenshots

| Home | Training Hub |
|:---:|:---:|
| ![Home](screenshots/home.png) | ![Training Hub](screenshots/training.png) |

| Activities | Activity Detail |
|:---:|:---:|
| ![Activities](screenshots/activities.png) | ![Activity Detail](screenshots/activity-detail.png) |

| Statistics | Heat Map |
|:---:|:---:|
| ![Statistics](screenshots/statistics.png) | ![Heat Map](screenshots/heatmap.png) |

| Import | Merge |
|:---:|:---:|
| ![Import](screenshots/import.png) | ![Merge](screenshots/merge.png) |

## Getting Started

Pre-built images are published to Docker Hub with every release. All you need is Docker.

```bash
git clone https://github.com/fboucher/my-gpx-activities
cd my-gpx-activities/docker-compose
cp .env.example .env     # then edit .env
docker compose up -d
```

Open the web UI at **http://localhost:8081**. The API listens on **http://localhost:8080**.

The setup lives in [`docker-compose/compose.yaml`](docker-compose/compose.yaml) and [`docker-compose/.env.example`](docker-compose/.env.example).

## Configuration

Settings go in `docker-compose/.env` (gitignored). Every variable has a default, so the stack also starts without a `.env`.

| Variable | Purpose | Default |
|---|---|---|
| `APP_VERSION` | Docker Hub image tag. Use a release such as `0.5.1` to pin a version | `latest` |
| `WEB_PORT`, `API_PORT` | Host ports for the web UI and the API | `8081`, `8080` |
| `POSTGRES_DB`, `POSTGRES_USER`, `POSTGRES_PASSWORD` | Database name and credentials. Change the password | `gpxactivities`, `postgres`, `postgres` |
| `INTERVALS_ICU_ATHLETE_ID`, `INTERVALS_ICU_API_KEY` | Intervals.icu credentials. Leave empty to turn sync off | empty |
| `INTERVALS_ICU_SYNC_INTERVAL_HOURS` | Hours between background syncs | `6` |

### Intervals.icu sync

Sync is optional. Find your athlete ID and API key in Intervals.icu under Settings, Developer Settings. Once both are set, the app syncs on start and then every `INTERVALS_ICU_SYNC_INTERVAL_HOURS` hours. The first run pulls the last 30 days. Later runs recheck the previous 7 days to catch late data. You can also sync on demand, with a custom date range, from the Training Hub.

## Development

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Docker](https://www.docker.com/products/docker-desktop/), which runs PostgreSQL.

```bash
git clone https://github.com/fboucher/my-gpx-activities
cd my-gpx-activities/my-gpx-activities
dotnet run --project my-gpx-activities.AppHost
```

[Aspire](https://aspire.dev) starts PostgreSQL, pgAdmin, the API and the web app. Its dashboard, whose URL is printed in the console, links to each of them. In development the API serves Swagger UI at `/swagger`.

Run the tests with `dotnet test`. The integration tests start their own PostgreSQL container.

The `.env` file is not used when running from source. Store the Intervals.icu credentials as user secrets instead:

```powershell
dotnet user-secrets init --project my-gpx-activities.ApiService
dotnet user-secrets set "IntervalsIcu:AthleteId" "<your-athlete-id>" --project my-gpx-activities.ApiService
dotnet user-secrets set "IntervalsIcu:ApiKey" "<your-api-key>" --project my-gpx-activities.ApiService
```

The stack is .NET 10 with Aspire, Blazor Server with MudBlazor, PostgreSQL and NUnit. Build commands and code conventions are in [AGENTS.md](AGENTS.md).

## Roadmap

Planned work and ideas live in the [issue tracker](../../issues).

## Contributing

Bug reports, ideas and pull requests are welcome. Start with [CONTRIBUTING.md](CONTRIBUTING.md). Everyone is expected to follow the [Code of Conduct](CODE_OF_CONDUCT.md).

## License

MIT, see [LICENSE](LICENSE).
