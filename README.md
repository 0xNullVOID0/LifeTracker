# LifeTracker

LifeTracker is a very specific personal insight and analytics platform designed to uncover interesting long term correlations across varying life data streams.

Instead of leaving personal data and metrics locked inside separate isolated "walled gardens" (smartwatch biometrics, smart home sensors, desktop activity tracking, and hardware monitors), LifeTracker unifies everything under custom database ownership to draw meaningful and interesting insights over long periods of time.

[![CI/CD](https://github.com/0xNullVOID0/LifeTracker/actions/workflows/ci-cd.yml/badge.svg)](https://github.com/0xNullVOID0/LifeTracker/actions/workflows/ci-cd.yml)
![Production](https://img.shields.io/github/deployments/0xNullVOID0/LifeTracker/production?label=production&logo=microsoftazure)
![Commit Activity](https://img.shields.io/github/commit-activity/m/0xNullVOID0/LifeTracker)
![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![Python](https://img.shields.io/badge/Python-3.12-3776AB?logo=python&logoColor=white)
![PostgreSQL](https://img.shields.io/badge/PostgreSQL-18-4169E1?logo=postgresql&logoColor=white)
![Docker](https://img.shields.io/badge/Docker-Containerized-2496ED?logo=docker&logoColor=white)


[Live demo](https://lifetracker-adfrcsapexfubea8.swedencentral-01.azurewebsites.net/home?range=week&date=2026-10-12) · [Scalar API explorer](https://lifetracker-adfrcsapexfubea8.swedencentral-01.azurewebsites.net/scalar) · [Quick start](#quick-start) · [Architecture](#system-architecture)

## The Core Goal: Finding Long-Term Correlations & Insights

Data collection is just step one. The real power comes from combining long-term datasets to analyze how different aspects of daily life interact, here's some examples of the initial plan:

- **Environment, Exercise & Sleep:** How room climate measurements (ESP32 with SCD40 sensor), local weather (Buienradar) and periods of regular vs less/to no exercise directly impact sleep quality and HRV.

- **Stress & Physical State:** How staying up late or changing exercise frequency can impact baseline resting heart rate over weeks or months.

- **Activity & Physiology:** Correlating desktop usage (ActivityWatch) or competitive gaming performance (e.g., *Deadlock*, *League of Legends*) with real-time biometric spikes to quantify stress during specific matches and how your performance could alter those results, such as a bad frustrating loss vs a hard fought win.

- **Hardware(implemented soon), Climate & Software Workloads:** Tracking how the weather and differing seasons combined with desktop activity like idling, heavy development environments or extensive gaming sessions directly impact hardware performance and metrics such as temps, voltages and CPU/GPU usage. Since as far as im aware no real hardware monitor exists that actually combines your specific desktop activity, so this would bridge another common gap between different applications and data sets. Also seeing how long term heavy load could affect room temperature would be interesting.

ActivityWatch is disabled in demo due to least focus and also privacy concerns for making that public till curated slice or Seeder is made, rest of the data is a 2 week slice of Garmin data with indoor climate data from Sep 11th till now(with some gaps around start Dec) which i'm fine with sharing.

**Grocery receipt scanning** turns a receipt photo into recognized items and Cronometer food matches with nutrition info and detailed micro nutrients if available(NCCDB).

> [!IMPORTANT]
> **For Reviewers:** This is a **personal** stack built around specific hardware, accounts, and live data streams. Because it is designed solely for a single-user(as of now), reviewers will not have a matching Garmin watch, ActivityWatch instance, or physical ESP32 with climate sensor.
>
> Local Compose defaults to **Demo** with seeded Garmin days and a prefilled Scalar token. The public Azure demo uses curated data. The demo password is **`demo`**.
>
> **Live Azure (HTTPS, API + SPA in one container):**
> - Production:
>   - [Frontend](https://lifetracker-adfrcsapexfubea8.swedencentral-01.azurewebsites.net/home?range=week&date=2026-10-12)
>   - [Scalar](https://lifetracker-adfrcsapexfubea8.swedencentral-01.azurewebsites.net/scalar)
>   - [OpenAPI Specification](https://lifetracker-adfrcsapexfubea8.swedencentral-01.azurewebsites.net/openapi/v1.json)
>   - [Health Check](https://lifetracker-adfrcsapexfubea8.swedencentral-01.azurewebsites.net/health)
> - Staging (less filled DB): 
>   - https://lifetracker-staging.azurewebsites.net/ 
>   - [Health Check](https://lifetracker-staging.azurewebsites.net/health)
>
> Local: `docker compose up --build -d` http://localhost:5071/scalar (Frontend hasn't been included into docker compose yet, currently just with the CD pipeline for the Azure deploy)

## AI Insights Assistant (RAG)
#### *WIP & more data integrations coming: ActivityWatch, PC Hardware Telemetry*

The Assistant answers questions across **Garmin**, **RoomClimate**, and **Weather(Buienradar)** for a selected date range. It queries telemetry by date, builds daily summaries and range rollups on demand without a stored summary cache, and sends them to OpenRouter. Answers can link to cited days on the dashboard.

The Assistant is still in **Phase 1 of RAG development**. For now, date-filtered SQL and aggregate statistics work well for questions about a selected range of up to 180 days. That includes indoor climate and outdoor weather, which the Assistant summarizes by day alongside indoor events detected from five-minute averages. Vector search may become more useful as the database grows and more datasets are integrated, especially for finding similar events across longer periods or searching unstructured data.

- **Indoor events:** Five-minute averages help identify sustained high CO₂, rapid CO₂ drops consistent with ventilation, and rapid temperature changes. These are detected patterns, not proof of what caused them.
- **Scope:** The default is 30 days; the maximum is 180 days. ActivityWatch and Cronometer data are not sent to the Assistant. Local model support is planned, not implemented.
- **Availability and privacy:** In Demo mode **5 asks hour** per IP are allowed. It requests ZDR(zero data retention) routing and denies provider data collection, but inference is still remote. See [Config](#config) for local prompt logging and optional production climate reads.

### Using the Assistant

Ask questions across the Garmin, RoomClimate, and Buienradar data sets and jump to the cited days:

1. Open **Assistant** (`/assistant`) and pick a range — **Last 7 days**, **30**, **90**, or **180**, or set custom start/end dates.
2. Ask a question, such as *"When was indoor CO₂ highest? List the top three periods with sustained CO₂ above 1,200 ppm."*
3. When an answer includes **Cited days**, click one to open that day on **Home**.

![Assistant page showing rapid indoor CO2 drops, concurrent temperature changes, and cited days](screenshots/assistant-ventilation.png)

## Grocery Receipt Scanning (still early WIP)

Snap a photo of a grocery receipt and LifeTracker turns it into recognized line items matched against Cronometer/NCCDB foods, with nutrients reported **per 100 g**. Deposit and non-food lines are skipped, and each match is a candidate to review before use, nothing is written to a Cronometer diary(yet).

**How the vision extraction works.** The bridge sends the photo to a vision model through **OpenRouter**, defaulting to **`google/gemini-3.8-flash`** a cheap, vision-capable model that supports strict structured output. It runs as a single call against a JSON schema rather than OCR-then-parse, because the layout is what tells a discount apart from a `2 x 1.99` line. The prompt keeps receipt text verbatim (abbreviations intact), uses only stated weights or package sizes, flags unreadable lines as ambiguous with lower confidence, and forbids inventing items. The model id is overridable via `RECEIPT_SCAN_MODEL` for A/B testing.

**Micro- and macronutrients.** After extraction, each item is searched against Cronometer foods and the best candidates get full per-100 g nutrient profiles from Cronometer's mobile API (NCCDB values where available). Candidates carry up to 10 food matches because Dutch receipt lines are ambiguous abbreviations, and the response serves both a simple macronutrient view and the detailed full nutrient list, including vitamins and minerals when the source food provides them. Results are cached by food id.

Scans share a global quota across callers, not per IP. See [Receipt Scanning & Nutrition](#receipt-scanning--nutrition-optional) for limits and setup.

## Frontend


Separate repo: [0xNullVOID0/LifeTracker-Frontend](https://github.com/0xNullVOID0/LifeTracker-Frontend) — SPA with React + TypeScript and Vite, frontend that plugs into LifeTracker's .NET API

> [!IMPORTANT]
> **Can still be subject to major changes** in design, layout and functionality.

![Weekly dashboard showing heart rate, sleep stages, and overnight HRV](screenshots/weekly-health.png)

![Weekly outdoor weather showing temperature, humidity, rainfall, and solar power](screenshots/outdoor-weather.png)

![Weekly indoor climate showing CO2, temperature, and humidity](screenshots/indoor-climate.png)

## System Architecture

```mermaid
---
config:
  layout: elk
---
flowchart TB
  subgraph Sources["Devices & External APIs"]
    %% Group the hardware chains so ELK keeps them adjacent and evenly spaced.
    subgraph Wearable[" "]
      Watch["Smartwatch"] --> Phone["Phone"] --> GC["Garmin"]
    end
    subgraph Sensor[" "]
      SCD40["SCD40 sensor"] --> ESP["ESP32"]
    end
    BR["Buienradar"]
    AW["ActivityWatch (local)"]
  end

  subgraph Stack["LifeTracker"]
    UI["React SPA / Scalar"] <-->|JWT| API[".NET 10 API"]
    API <-->|Sync| GarminBr["Garmin Bridge (Python)"]
    API <-->|"EF Core + SQL"| DB[("Postgres 18")]
    API <-->|"Receipt scan"| CronBr["Cronometer Bridge (Python)"]
  end

  subgraph Cloud["External Services"]
    OR["OpenRouter (LLM Gateway)"]
    Cron["Cronometer"]
  end

  ESP -->|"Climate + device key"| Fn["Azure Function"] --> API
  GC <-->|OAuth| GarminBr
  BR <-->|"Weather feed"| API
  AW <-->|"Activity data"| API
  API <-->|"Assistant / RAG (ZDR)"| OR
  CronBr <-->|"Receipt vision"| OR
  CronBr <-->|"Food + nutrition"| Cron

  style Sensor fill:none,stroke:none
  style Wearable fill:none,stroke:none
```

Smartwatch → phone → Garmin is independent. The .NET API only talks to Garmin through the Python Bridge(using the unofficial `garminconnect` library) and only on `POST /sync/*`. GETs read Postgres.

The SPA and Scalar use JWTs to call the API. The ESP32 uses a device key and can post directly to `/api/room-climate` or through the Azure Function relay shown above. The API uses EF Core and SQL aggregation for Postgres, API keys for both bridges, and reads Buienradar and ActivityWatch directly. The Garmin Bridge fetches data using OAuth. The API sends Assistant prompts to OpenRouter with ZDR. The Cronometer Bridge uses OpenRouter for receipt vision and Cronometer for food search and nutrition.

## Stack

| Component       | What it is                                                                                                           |
|-----------------|----------------------------------------------------------------------------------------------------------------------|
| LifeTracker API | ASP.NET 10 Core Web API(Minimal APIs), JWT for Auth, OpenAPI / Scalar with prefilled JWT Bearer for dev and demo     |
| PostgreSQL 18   | Centralized database (Compose + Azure Flexible Server). Golden record of all integrations. EF Core + migrate-on-boot |
| Garmin bridge   | Python FastAPI + `garminconnect`(unofficial library). Tokens on a Docker volume. Shared API key for Auth with the .NET client |
| Cronometer bridge | Python FastAPI service that uses OpenRouter to extract receipt items and Cronometer to find food matches and nutrient profiles |
| ESP32 + SCD40   | Pushes CO₂ / temp / humidity to `POST /api/room-climate`                                                             |
| ActivityWatch   | Desktop activity tracker integration from your/user's local AW server                                                |
| Buienradar      | Polls the configured weather station; defaults to Heino (`6278`)                                                    |
| Azure           | App Service (Linux container) + Azure Database for PostgreSQL 18, HTTPS at the reverse proxy                    |
| GitHub Actions  | CI: .NET build + unit tests + High/Critical NuGet vulnerability gate + EF migration drift check, Python bridge `pytest` matrix, Docker build; on `master`: ACR push, staging deploy + `/health` probe, manual production gate |

Compose runs **API + Postgres**. The Python Garmin Bridge is a Docker Compose **profile** (`garmin`), not part of the default Demo stack. Port **9002 is not published** on the default compose file; the API reaches the bridge on the Docker network. `docker-compose.override.yml` is for local poking at the sidecar. 

**Azure App Service**

The deployment image runs the API and the Python bridge in the same container. Set `APIs__Cronometer=http://127.0.0.1:9003/cronometer/`. Set `CronometerBridge__ApiKey` and `CRONOMETER_BRIDGE_API_KEY` to the same generated secret, and add `CRONOMETER_USERNAME`, `CRONOMETER_PASSWORD`, and `OPENROUTER_API_KEY` as App Service environment variables. Do not use the demo bridge key on a public host. The bridge restarts independently if it crashes, so the site can stay up while scans are unavailable.

## Deployment

| Tier | What | Where | How it's deployed |
|---|---|---|---|
| Local | API + PostgreSQL + optional Garmin & Cronometer bridge | `docker compose up --build -d` | `http://localhost:5071/scalar` (SPA Frontend image in local Docker isn't setup yet) |
| Staging | Separate App Service and DB, shared B1 plan | lifetracker-staging.azurewebsites.net | GitHub Actions deploys the verified release image after `.NET`, bridge, and Compose checks pass |
| Production | Main App Service and DB with Cronometer bridge | https://lifetracker-adfrcsapexfubea8.swedencentral-01.azurewebsites.net/ | Queued after successful staging on a `master` push or an explicit promotion; uses the `production` environment gate |

Staging and Production enforce HTTPS with HTTPS Only enabled and HTTP redirects to HTTPS with `301`, and `https://lifetracker-staging.azurewebsites.net/health` returns `200 Healthy`.

Because both Azure apps share one B1 App Service Plan, staging traffic competes with prod for CPU/memory which shouldn't be a problem with such minimal traffic, isolated staging would need a second plan (extra cost). Both databases sit on the same PostgreSQL Flexible Server (`pg-lifetracker-prod`) under separate names (`lifetracker` / `lifetracker_staging`)

After CI passes on `master`, the release job builds an image tagged with the backend and frontend commit hashes. Staging deploys that tag and checks `/health`. The production job uses the same tag after staging succeeds, manual approval depends on reviewer rules configured for the GitHub `production` environment.

**Data & Privacy Scope (Azure Demo vs. Local)**

Both Azure **Staging** and **Production** run in `Demo` mode. The public demo is intended to expose only curated Garmin and climate data, not full personal history. ActivityWatch, and Garmin sync/backfill are disabled in Demo. Receipt scanning, when configured, sends uploaded photos to OpenRouter and can retain scan artifacts on the host.

**Cache & Privacy**

Search results and nutrient profiles are cached separately under `CRONOMETER_DATA_DIR/cache` (or `CRONOMETER_CACHE_DIR`). Entries do not expire by default, but each cache has a size cap. The bridge also saves the original photo and enriched JSON for successful scans under `CRONOMETER_DATA_DIR/logs` (or `CRONOMETER_LOG_DIR`) and logs cache hits and misses. Receipt artifacts may contain personal data and are not automatically pruned(yet, need to add proper seperate logging and 30 day wipes).

## Security & Auth

| Who                             | How                                                                                                                                               |
|---------------------------------|---------------------------------------------------------------------------------------------------------------------------------------------------|
| User / Scalar                   | JWT Bearer (HS256). Prefilled in Scalar for Demo and Development; otherwise `POST /api/auth/token` with `{ "password": "<JWT:Password>" }`        |
| .NET → Python bridges           | Shared `X-API-Key` (`GarminBridge__ApiKey` / `CronometerBridge__ApiKey`) checked with `hmac.compare_digest` in `bridges_common`                  |
| ESP32                           | `X-Device-ID` + `X-API-Key` (no JWT) via `DeviceKeyFilter`                                                                                        |
| Hybrid Climate Export           | Opt-in `X-Assistant-Climate-Key` (`AssistantClimate:ExportApiKey`); returns `404` when unconfigured and `401` on mismatch                       |
| Anonymous / Unauthorized routes | `/`, `/health` (Postgres readiness), `/health/live` (liveness), OpenAPI / Scalar, `POST /api/auth/token`, `POST /api/room-climate` (device headers required) |

- **Constant-time secret checks & key hygiene:** Passwords, device keys, and climate export keys are compared via SHA-256 hash-first `CryptographicOperations.FixedTimeEquals` (`PasswordVerifier`) in `.NET` and the Azure Function (`Esp32Ingest`), and `hmac.compare_digest` in Python (`bridges_common`). Secrets (`JWT:Key`, `JWT:Password`, `OpenRouter:ApiKey`, bridge keys) are excluded from committed `appsettings.json` and loaded via environment variables, user secrets, or gitignored `appsettings.Development.json`.
- **Rate limiting & request bounds:** Auth tokens default to `5/min` per IP. Assistant asks allow `5/hour` per IP (500-character question cap, 180-day maximum), and climate exports have a separate `10/min` per-IP quota. Receipt scans share `3/hour` and `15/24h` across callers on each API instance.
- **Transport & outbound HTTP hardening:** Azure App Service enforces HTTPS-only with `ForwardedHeadersOptions`; `ProductionClimateClient` requires an `https://` origin, disables redirects (`AllowAutoRedirect = false`), and redacts `X-Assistant-Climate-Key` from HTTP client logs.
- **Demo isolation & AI privacy:** ActivityWatch, and room-climate ingest are disabled in Demo. The server-to-server climate export can be explicitly enabled with its own key. Assistant calls request `provider: { data_collection: "deny", zdr: true }` from OpenRouter.
- **CI supply-chain gate & scope note:** `ci-cd.yml` runs `actions/checkout` with `persist-credentials: false` and fails the build on `High`/`Critical` NuGet CVEs. Authorization is intentionally single-user (JWT issues a single `"admin"` role claim; no multi-tenant RBAC).

## HTTP surface

> [!IMPORTANT]
> Local Compose / `dotnet run` is **HTTP**. Azure App Service is **HTTPS** (TLS at the reverse proxy, Demo env, not a complete Production environment yet but almost).

`date` query is `yyyy-MM-dd`, defaults to today, future / garbage → 400 (`DateQueryMiddleware`(for param binding) & `DateQueryFilter`). Missing row → 204. Bridge down on sync → 503.

**Garmin GETs are from applications own database**

| Method | Path |
| --- | --- |
| GET | `/api/garmin/heartrate` |
| GET | `/api/garmin/stress` |
| GET | `/api/garmin/sleep` |
| GET | `/api/garmin/hrv` |
| GET | `/api/garmin/sleep/awake-window` |
| GET | `/api/garmin/day` (HR + stress required, sleep & HRV optional) |
| GET | `/api/garmin/all` (any of HR, stress, sleep, or HRV) |
| POST | `/api/garmin/sync/heartrate` |
| POST | `/api/garmin/sync/stress` |
| POST | `/api/garmin/sync/sleep` |
| POST | `/api/garmin/sync/day` |
| POST | `/api/garmin/sync/backfill?days=14&end=yyyy-MM-dd` (optional `end` defaults to today; returns `202` and a status URL; disabled in Demo) |
| GET | `/api/garmin/sync/backfill/{id}` (latest job status; disabled in Demo) |
| POST | `/api/garmin/sync/range?start=yyyy-MM-dd&end=yyyy-MM-dd` (inclusive; end defaults to start; default maximum 31 days) |

Backfill runs one job at a time, oldest first, in batches of up to 31 days with a three-minute cooldown by default. The status URL is returned in `Location`. A backend restart interrupts the job and clears its in-memory status, but days already saved remain in PostgreSQL.

Dated(date param) Garmin endpoints use a neat shared routing abstraction pipeline (`DateQueryFilter` + `MapGarminGet` / `MapGarminPost`(with `EnsureBridgeAvailable` as well)) to eliminate a lot of boilerplate handler duplication.

`GarminDay` is a composite / response type, not a table. Heart / stress / sleep are separate rows joined on `Date`.

**Everything else**

| Method | Path | Notes |
| --- | --- | --- |
| GET/POST | `/api/buienradar` | GET from DB, POST pulls the feed |
| POST | `/api/room-climate` | ESP32 ingest |
| GET | `/api/climate/available-days?month=yyyy-MM-01` | Days with indoor or outdoor readings; used by the dashboard date picker |
| GET/POST | `/api/activity-watch` | GET from DB; `POST /sync/all` and `/sync/new` need local AW |
| POST | `/api/cronometer/receipts/scan/nutrition` | JWT + multipart `photo`; returns food matches and per-100 g nutrients |
| GET | `/health` | Readiness: database connectivity; 503 when unavailable |
| GET | `/health/live` | Process liveness only; no database check |
| POST | `/api/assistant/ask` | JWT; JSON `question`, optional `start` and `end`; default last 30 days, maximum 180 inclusive; |
| GET | `/api/assistant/oldest-date` | JWT; oldest available telemetry date and window limit; |
| GET | `/api/assistant/climate-summaries?startDay=yyyy-MM-dd&endDay=yyyy-MM-dd` | Optional server-to-server export; dedicated key; max 180 inclusive days |
| GET | `/api/assistant/climate-summaries/oldest-date` | Optional server-to-server export; dedicated key |

See Scalar for documented routes. The two server-to-server climate export routes are intentionally excluded from OpenAPI.

## Project Structure

```text
LifeTracker.slnx
docker-compose.yml
docker-compose.override.yml          # local-only; host-bind the bridge
├── LifeTracker/                     # .NET 10 API
│   ├── Endpoints/                   # Minimal API groups + Garmin route helpers
│   ├── Filters/                     # DateQueryFilter, DeviceKeyFilter
│   ├── DTOs/                        # Data Transfer Objects shaping external API payloads
│   ├── Entities/                    # EF Core database models mapped to PostgreSQL
│   ├── Services/                    # Core business and persistence logic
│   ├── Bridges/
│   │   ├── garmin/                  # Python FastAPI bridge/sidecar
│   │   ├── cronometer/              # Python FastAPI receipt scanner and nutrition bridge
│   │   └── ESP32RoomClimate/        # C++ .ino firmware + secrets.example
│   └── Dockerfile
└── LifeTracker.Tests/               # WebApplicationFactory + mapper/persistence tests
```

## DTOs vs entities (on purpose)

Typical REST practice is to split **request/response DTOs** from **EF entities** so the public JSON never is the database row. LifeTracker does the opposite for **outbound** data, on purpose.

| Type | Role |
| --- | --- |
| **DTO** (`LifeTracker/DTOs`) | *Their* JSON. Garmin Connect, Buienradar feed, ActivityWatch. Field names and nulls we don't control. Used only while ingesting/mapping. |
| **Entity** (`LifeTracker/Entities`) | *Our* golden record: trimmed, named, and typed the way it is stored. GET routes return these. Scalar's schemas are those types serialized to JSON. |

## Quick start

```bash
docker compose up --build -d
```

After automatic migrate + Demo seed:


| API Overview | URL |
| --- | --- |
| Scalar | http://localhost:5071/scalar |
| OpenAPI Specification | http://localhost:5071/openapi/v1.json |
| Health Check| http://localhost:5071/health |

Default compose env is **Demo**: Scalar has a Bearer token already, Garmin tables get seed data, ActivityWatch and room-climate ingest return 503. Compose does not deploy Azure; that is a separate App Service + Postgres 18 instance.

### Garmin (optional):
Need Garmin account with actual data from a Garmin Smartwatch
```bash
cp LifeTracker/Bridges/garmin/.env.example LifeTracker/Bridges/garmin/.env
# GARMIN_EMAIL / GARMIN_PASSWORD
docker compose --profile garmin up --build -d
```

Bridge health is then on the container network (`http://garmin:9002/garmin/health`). The default Compose API still runs in Demo. To sync real history, run the API in Development with the bridge configured. In the SPA, use **Sync → Backfill**, choose a date range, and select **Start backfill**. Only bind 9002 on the host if you use the override file.

Run the API from Visual Studio: start `db` (and the bridge profile if you need sync), then copy `LifeTracker/appsettings.Development.example.json` to `LifeTracker/appsettings.Development.json` (gitignored) or set `JWT:Key` / `JWT:Password` in user secrets. `appsettings.json` leaves them empty on purpose.

### Receipt Scanning & Nutrition (optional)

In Scalar, use `POST /api/cronometer/receipts/scan/nutrition` with a JWT bearer token and a multipart file field named `photo`. The bridge sends the photo to OpenRouter to extract receipt details and line items, then looks up food matches and nutrient profiles in Cronometer.

- The response includes receipt metadata, recognized items with food candidates, and skipped lines such as bottle deposits. Candidates include nutrient amounts and units on a **per-100 g basis**, not totals for the receipt or the amount eaten. Review the match before using the values; the endpoint does not write to a Cronometer diary.
- The bridge uses up to two searches per item, with the item name first and a store-specific spelling or receipt-text fallback when available. Known items can bypass search; for example, `AH WATER KZH` maps directly to NCCDB's `Sparkling Water, Unsweetened` (`463578`).
- The API admits **3 scans per hour and 15 per 24 hours**, shared across callers (not per IP). Over-limit requests return `429 Too Many Requests` with `Retry-After` in seconds. An admitted scan counts even if the bridge fails; the quota resets on API restart(for now).

**Local Docker Compose**

Set `CRONOMETER_USERNAME`, `CRONOMETER_PASSWORD`, and `OPENROUTER_API_KEY` in `LifeTracker/Bridges/cronometer/.env` using the sidecar's `.env.example` as a reference. Set `CRONOMETER_BRIDGE_API_KEY` in the root `.env` to override the shared Compose demo key.

```bash
docker compose --profile cronometer up --build -d
```

Port 9003 stays private unless you use the local override. Compose checks sidecar liveness at `/cronometer/health`; that check does not contact the providers.

For a host-run .NET API, use the local Compose override to publish 9003 on loopback. Set the same shared key in .NET user secrets as `CronometerBridge:ApiKey`; Development already defaults to the demo key.


## Tests

```bash
dotnet test LifeTracker.slnx --filter "Category!=Integration"

# From each bridge directory (garmin and cronometer)
uv sync --locked --python 3.12 --group dev
uv run --no-sync pytest -q
```

CI runs on pull requests, pushes to `master`, and manual dispatches:
- **`dotnet-ci`**: Builds, runs unit and disposable PostgreSQL tests, uploads TRX and coverage, and checks EF model/migration drift.
- **`bridge-tests`**: Runs both bridges' locked `pytest` suites without external login credentials.
- **`compose-smoke`**: Builds the API with a stub frontend, starts it against a fresh PostgreSQL database, and checks `/health` after startup migrations.
- **`release-image`, `deploy-staging`, `deploy-production`**: Non-PR runs on `master` only. Build once with the real SPA, then verify staging before deploying and verifying the same release in production.
- **`integration.yml`**: Runs live-network Buienradar tests nightly and on demand, outside the release gate.

`WebApplicationFactory` tests use in-memory EF, a test JWT, and a stub `HttpMessageHandler` for the bridge.

### Why only Buienradar is tested against a live service

The [nightly and on-demand workflow](.github/workflows/integration.yml) fetches the public Buienradar feed to check that the app can still read and store a Heino station measurement. The feed requires no credentials, and the test writes only to an in-memory database. Feed outages or unexpected responses do not block releases.

| Integration | What CI tests | Why this approach |
| --- | --- | --- |
| **[Buienradar](https://data.buienradar.nl/2.0/feed/json)** | Live feed in the scheduled workflow; fixture responses in routine CI. | The public, read-only feed is useful for detecting changes to the upstream response. |
| **[Garmin](https://connect.garmin.com/)** | Bridge tests and API tests with stubbed bridge responses. | Live sync would require giving CI access to a personal account. Session expiry and login challenges would make the check unreliable. |
| **[Cronometer](https://cronometer.com/)** | Bridge tests without signing in to the upstream service. | Live food lookups require a personal login through an unofficial protocol. Automated sign-ins can be blocked. |
| **[OpenRouter](https://openrouter.ai/)** | Assistant API tests with stubbed HTTP responses. | Live requests require an API key, can incur charges, and can return different answers to the same prompt. Stubs let CI check how the app handles responses consistently. |

## Config

| What | Where |
| --- | --- |
| Postgres | compose / `ConnectionStrings__DefaultConnection` |
| JWT | `JWT__Key`, `JWT__Issuer`, `JWT__Audience`, `JWT__Password` |
| Bridge URL + key | `APIs__GarminConnect`, `GarminBridge__ApiKey` |
| Garmin login | `LifeTracker/Bridges/garmin/.env` (gitignored). Tokens: `garmin_tokens` volume |
| Garmin backfill cooldown | `RateLimiting__GarminSync__BackfillCooldownSeconds` (default `180`) |
| Weather station | `Buienradar__StationId` (default `6278`, Heino) |
| ESP32 | `ESP32__DeviceID`, `ESP32__APIkey` (names follow the options class) |
| Assistant model | `OpenRouter__ApiKey` (falls back to `OPENROUTER_API_KEY`), `OpenRouter__Model` |
| Assistant content logging | `AssistantLogging__LogContent` (default `true`). When off, request logs keep only method/path/status/latency and OpenRouter diagnostics drop the question, answer, prompt context and upstream error body. |
| Climate export (source server) | `AssistantClimate__ExportApiKey`; leave unset to disable the export routes (404). Configuring it opts in even in Demo. |
| Remote climate (Assistant host) | `AssistantClimate__ProductionBaseUrl` (HTTPS origin), `AssistantClimate__ProductionApiKey` (same secret as source export key). Leave both unset for local climate. When remote reads fail, the answer omits climate/weather rather than silently substituting local data. |

Compose Demo values are placeholders. Do not reuse them on a public host.

Keep API and export keys in secret configuration, not source control. Do not enable the Assistant for data that must stay on-device. Provider ZDR does not disable application logs: Assistant questions, answers, and prompt context are logged by default. Set `AssistantLogging__LogContent=false` to keep request metadata without Assistant content. Log file persistence depends on how the host mounts storage.

## Limitations & Roadmap

**Very specific personal platform, not a product. Unofficial Garmin & Cronometer API, personal hardware(ESP32, Garmin smartwatch), rate limits if you hammer sync and other 3rd party software like ActivityWatch required to make actual and full use of the application/platform**

Currently the state of the application has mostly been integrating all these different data sources and not creating much novel data or insights with yet but now with the Assistant/RAG integrated the possibilities dynamic insights have skyrocketed even with the RAG still being in it's very early stages (Phase 1). 

- Local Compose is HTTP. Azure App Service is HTTPS.

- Timezones might not be properly aligned in every spot yet

- Data coverage varies by source and date. Comparisons across datasets depend on days with overlapping readings, and detected events such as rapid CO₂ drops can suggest ventilation without confirming its cause.

- Local AI inference is not implemented yet, currently all Inference is still done through OpenRouter, even with ZDR options only locally run (or external encrypted?) AI models/inference can gaurantee total privacy and be fully trusted.

- ActivityWatch hasn't really been touched since initial development, even with it being the biggest privacy risk it can still be integrated better and have different tiers for privacy allowance such as limited filtered data through OpenRouter and a full data mode for local AI inference.

- Receipt scans return candidate food matches with their (micro)nutrients for review. Saving reviewed scans and logging items to a Cronometer diary remain future work.

- Test coverage with unit & integration tests can still be better, and needs to be expanded more.
