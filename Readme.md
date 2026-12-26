# Naturalist Atlas (自然地图志)

> A nature exploration & observation map, powered by open biodiversity data from **iNaturalist** and **GBIF**.

English | [简体中文](Readme_cn.md)

See the [upgrade and verification guide](documents/DeploymentDocuments/Atlas-Upgrade-And-Verification.md) for the six database migrations, rollout order, isolated tests and collector replay results.

**Naturalist Atlas** is a read-only map for exploring real-world species observations. Observation uploads stay on the source platforms. The map opens the enabled city in the shared URL, then falls back to the configured default city or the first enabled city.

---

## Features

- 🗺 **Map exploration** — Filter by taxon, month or ten-day period, quality and photo availability. The map clusters up to 8,000 city points and fetches a smaller viewport when the city results are truncated. The list follows the visible area, including across cities in global view.
- **Bundled vector basemap** — The browser caches land, lakes, bilingual labels, national and regional boundaries, and available municipal boundaries. The layers menu offers OpenFreeMap for street and building detail.
- 🐦 **Species** — Rank by records, observers or rarity (research grade only). Share the search, order and page, export up to 500 rows as CSV, or explore the species profile, photos, ancestry and similar species.
- 🌸 **Phenology** — Charts identify their source and explain any fallback to local records. The full-year matrix exports all selected rows to PNG in the displayed order, with the active filters.
- 🏙 **City overview** — See 12-month trends, taxon distribution, rising stars, the last successful incremental sync and the latest source publication time.
- 🎯 **Collection gaps** — Explore species recorded nearby but missing locally. Photos show source credits and flag unknown licenses.
- 🚩 **Content safety** — Report an observation from its detail view. Open tabs recheck public visibility when active and on return. A version change or expired check clears old records, including open photos.
- 🛠 **Management site** — geography, taxa, reports and charting. Preview, apply and undo moderation batches by source account or explicitly selected observations. Edit job settings independently of progress.
- 🔄 **Dual-source collector** — iNaturalist and GBIF run independently. Jobs for each source are serialized, prioritize incremental sync, resume from checkpoints and skip redundant updates.

## Tech Stack

| Layer | Technologies |
| --- | --- |
| Backend | .NET 8, custom **Rampage** framework (MVC / DAL / scheduler), PostgreSQL |
| Admin site | ASP.NET Core Razor (build-time compiled), Bootstrap 5, jQuery, Chart.js |
| Frontend | Vue 3 + Vite + TypeScript, MapLibre GL, supercluster, Pinia, TanStack Query, vue-i18n, Naive UI, ECharts, Vitest |
| Data sources | [iNaturalist API v2](https://api.inaturalist.org/v2/docs/), [GBIF Occurrence API](https://www.gbif.org/developer/summary) |

## Project Structure

```
Rampage.NaturalistAtlas/
├── Rampage.NaturalistAtlas.Net/                  # .NET 8 backend (see its Readme.md)
│   ├── Rampage.NaturalistAtlas.Model             # Po / Dto / Enums / Filters
│   ├── Rampage.NaturalistAtlas.Common            # Project-level shared logic
│   ├── Rampage.NaturalistAtlas.DAL               # Data access layer (all SQL lives here)
│   ├── Rampage.NaturalistAtlas.BLL               # Business logic layer
│   ├── Rampage.NaturalistAtlas.WebApi            # Public + admin JSON API
│   ├── Rampage.NaturalistAtlas.ManagementSite    # Management site (Razor, port 5213)
│   ├── Rampage.NaturalistAtlas.Collector         # Data collection worker (iNat / GBIF ETL)
│   ├── Rampage.NaturalistAtlas.Tests             # Unit tests (xUnit)
│   └── Rampage.NaturalistAtlas.sln
├── Rampage.NaturalistAtlas.Web/                  # Vue 3 SPA frontend (dev port 5174)
└── documents/                                    # Product & design documents, table designs
```

## Getting Started

### Prerequisites

- .NET 8 SDK
- Node.js 24.15+ (24.x recommended for the current frontend test dependencies)
- PostgreSQL 14+

### 1. Database

For a new installation, run the [schema scripts](documents/DatabaseTablesDesign/Readme.md) in filename order in two empty databases. For existing installations apply only the pending upgrades. Historical table scripts drop existing tables.

- `NaturalistAtlas.TablesDesign` — business schema: country / province / city / taxon / observation / observation_hide_batch / atlas_visibility / sync_cursor / sync_log / report / emergence_stat / emergence_history / emergence_history_refresh / city_wanted_taxon, plus geo seed data (249 countries, 357 provinces, 362 cities)
- `NaturalistAtlas.Management.TablesDesign` — management schema: admins, menus, permissions, settings, operation logs

### 2. Backend

Check out the matching `Rampage` repository alongside this repository. Each host reads database connections, AES keys and other settings from its own `config/app.json` and environment overrides. Configure local settings before starting the two web applications.

```bash
# Public JSON API (http://localhost:5214)
dotnet run --project Rampage.NaturalistAtlas.Net/Rampage.NaturalistAtlas.WebApi

# Management site (http://localhost:5213)
dotnet run --project Rampage.NaturalistAtlas.Net/Rampage.NaturalistAtlas.ManagementSite
```

#### Logging upgrade and verification

WebApi, ManagementSite and Collector inherit **log4net 3.6.0** from `../Rampage/Rampage/Rampage.csproj`. Rebuild and republish all three after upgrading the shared framework. Existing packages retain their original dependencies.

Rampage takes the environment name from the first argument, then `DOTNET_ENVIRONMENT`, defaulting to `Development`. It loads `config/log4net.{environment}.config` from the host directory and falls back to `config/log4net.config` if the file is missing.

- Development and fallback configurations use `RollingFileAppender` at level `ALL`.
- `Production` uses `FileAppender` with `MinimalLock` and records `WARN` and above. Grant the service account write access to `__Logs/` and configure system log rotation for `naturalist-webapi.log`, `naturalist-admin.log` and `naturalist-collector.log`.

Use a working copy with test settings only. From the repository root, run these PowerShell commands to create local packages using the deployment script's Linux options. They do not deploy to a server.

```powershell
$net = 'Rampage.NaturalistAtlas.Net'
$env:NATURALIST_ATLAS_TEST_DATABASE = $null
dotnet build "$net/Rampage.NaturalistAtlas.sln" -c Release
dotnet test "$net/Rampage.NaturalistAtlas.Tests" -c Release --no-build
foreach ($name in 'WebApi', 'ManagementSite', 'Collector') {
    $hostName = "Rampage.NaturalistAtlas.$name"
    $out = "artifacts/log-check/$name"
    dotnet publish "$net/$hostName" -c Release -r linux-x64 --self-contained true `
        -p:RuntimeFrameworkVersion=8.0.34 -p:ServerGarbageCollection=false -o $out
    Select-String -Path "$out/$hostName.deps.json" -SimpleMatch '"log4net/3.6.0"'
}
```

Clear `NATURALIST_ATLAS_TEST_DATABASE` before testing to skip database cases. Run [test-atlas-db.ps1](scripts/test-atlas-db.ps1) separately for the full suite on disposable PostgreSQL. Verify the dependency manifest, `log4net.dll` and three logging XML files in each package. In isolation, check that `/healthz` returns `200 ok` on both web hosts. Write test messages to check Unicode, log IDs, exception text and production filtering of `INFO`.

For an offline Collector check, connect only to a disposable database with empty settings and city tables. Confirm there are no collection targets before starting with `Production --run-histogram`. Stop the headless process once the one-shot task completes. This check leaves external collection, target Linux filesystem permissions and log rotation untested.

### 3. Frontend

```bash
cd Rampage.NaturalistAtlas.Web
npm ci --include=dev
npm run dev        # http://localhost:5174
npm run build      # type-check + production bundle in dist/
npm test           # Vitest
node ../scripts/test-atlas-web.mjs  # isolated UI regression with mock API, Chrome and port 5197
```

### 4. Collector

```bash
dotnet run --project Rampage.NaturalistAtlas.Net/Rampage.NaturalistAtlas.Collector
```

`sync_cursor` stores the configuration version, progress and watermark separately. Jobs include incremental sync, backfill, taxon refresh, deletion checks, histograms and collection gaps. The process waits after `--run-wanted` completes. See the [collector guide](documents/ProductDocuments/NaturalistAtlas.Collector.md).

## Public API (JSON)

| Endpoint | Description |
| --- | --- |
| `GET /api/geo/search` · `GET /api/geo/cities` | Place search and enabled cities |
| `GET /api/geo/public-state` | Visibility version, recheck lifetime and default city ID |
| `GET /api/observation/points` · `GET /api/observation/list` · `GET /api/observation/{id}` | City or viewport points, paged cards and observation detail |
| `GET /api/species/rank` · `GET /api/species/{id}` · `GET /api/species/{id}/similar` · `GET /api/species/{id}/emergence` | Species rank, detail, similar species, emergence series |
| `GET /api/taxon/{id}/ancestors` | Taxon ancestry breadcrumb |
| `GET /api/phenology/matrix` | Phenology matrix (top species × 12 months) |
| `GET /api/stats/overview` | City overview statistics |
| `GET /api/gaps` | City collection gaps (wanted taxa) |
| `POST /api/report` | Submit a content report |

## Code Style

C# conventions are enforced via [.editorconfig](Rampage.NaturalistAtlas.Net/.editorconfig): PascalCase types/members, camelCase locals, `UPPER_SNAKE_CASE` constants, 4-space indentation, Allman braces (always braced), alphabetically sorted usings, single statement per line, and the Service/DAO naming rules (`Get…` / `…List` / `…Count` / `Save…` / `Remove/Delete` / `Update…`). SQL is allowed only in the DAL layer.

## Documentation (Chinese)

- [Management and permissions](documents/ProductDocuments/NaturalistAtlas.Management.md)
- [Collector scheduling and checkpoints](documents/ProductDocuments/NaturalistAtlas.Collector.md)
- [Deployment and operations](documents/DeploymentDocuments/NaturalistAtlas.DeploymentDocument.md)

- Product document: [documents/ProductDocuments/NaturalistAtlas.ProductDocument.md](documents/ProductDocuments/NaturalistAtlas.ProductDocument.md)
- Frontend design document: [documents/ProductDocuments/NaturalistAtlas.FrontendDesignDocument.md](documents/ProductDocuments/NaturalistAtlas.FrontendDesignDocument.md)
- Table designs: [documents/DatabaseTablesDesign/](documents/DatabaseTablesDesign/)
- Backend readme: [Rampage.NaturalistAtlas.Net/Readme.md](Rampage.NaturalistAtlas.Net/Readme.md)

## Author

**Nicholas Chow (XTiger1986)** · [1986z.com](https://1986z.com)

## License

This project is open sourced under the [MIT License](LICENSE).

The license covers this repository's own code only. Bundled third-party libraries and map data, as well as the observation photos shown in the app, remain under their respective licenses.
