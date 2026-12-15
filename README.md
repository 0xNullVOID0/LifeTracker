# LifeTracker

LifeTracker is a very specific personal insight and analytics platform designed to uncover interesting long term correlations across varying life data streams.

Instead of leaving personal data and metrics locked inside separate isolated "walled gardens" (smartwatch biometrics, smart home sensors, desktop activity tracking, and hardware monitors), LifeTracker unifies everything under custom database ownership to draw meaningful and interesting insights over long periods of time.

[![CI/CD](https://github.com/0xNullVOID0/LifeTracker/actions/workflows/ci-cd.yml/badge.svg)](https://github.com/0xNullVOID0/LifeTracker/actions/workflows/ci-cd.yml)
![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![Python](https://img.shields.io/badge/Python-3.12-3776AB?logo=python&logoColor=white)
![PostgreSQL](https://img.shields.io/badge/PostgreSQL-18-4169E1?logo=postgresql&logoColor=white)
![Docker](https://img.shields.io/badge/Docker-Containerized-2496ED?logo=docker&logoColor=white)
![Production](https://img.shields.io/github/deployments/0xNullVOID0/LifeTracker/production?label=production&logo=microsoftazure)
![Commit Activity](https://img.shields.io/github/commit-activity/m/0xNullVOID0/LifeTracker)


## The Core Goal: Finding Long-Term Correlations & Insights

Data collection is just step one. The real power comes from combining long-term datasets to analyze how different aspects of daily life interact, here's some examples of the initial plan:

- **Environment, Exercise & Sleep:** How room climate measurements (ESP32 with SCD40 sensor), local weather (Buienradar) and periods of regular vs less/to no exercise directly impact sleep quality and HRV.

- **Stress & Physical State:** How staying up late or changing exercise frequency can impact baseline resting heart rate over weeks or months.

- **Activity & Physiology:** Correlating desktop usage (ActivityWatch) or competitive gaming performance (e.g., *Deadlock*, *League of Legends*) with real-time biometric spikes to quantify stress during specific matches and how your performance could alter those results, such as a bad frustrating loss vs a hard fought win.

- **Hardware, Climate & Software Workloads:** Tracking how the weather and differing seasons combined with desktop activity like idling, heavy development environments or extensive gaming sessions directly impact hardware performance and metrics such as temps, voltages and CPU/GPU usage. Since as far as im aware no real hardware monitor exists that actually combines your specific desktop activity, so this would bridge another common gap between different applications and data sets. Also seeing how long term heavy load could affect room temperature would be interesting.

ActivityWatch is disabled in demo due to least focus and also privacy concerns for making that public till curated slice or Seeder is made, rest of the data is a 1 week slice for Garmin and climate data from Sep 11th till now(with some gaps around start Dec) which i'm fine with sharing.

**Grocery receipt scanning** turns a receipt photo into recognized items and Cronometer food matches with nutrition info and detailed micro nutrients if available(NCCDB).

> [!IMPORTANT]
> **For Reviewers:** This is a **personal** stack built around specific hardware, accounts, and live data streams. Because it is designed solely for a single-user(as of now), reviewers will not have a matching Garmin watch, ActivityWatch instance, or physical ESP32 with climate sensor.
>
> Default is **Demo mode** with seeded Garmin days(for local Docker install, Azure has real 1 week slice), Scalar with a prefilled JWT Bearer, password is **`demo`**.
>
> **Live Azure (HTTPS, API + SPA in one container):**
> - Production:
>   - [Frontend](https://lifetracker-adfrcsapexfubea8.swedencentral-01.azurewebsites.net/)
>   - [Scalar](https://lifetracker-adfrcsapexfubea8.swedencentral-01.azurewebsites.net/scalar)
>   - [OpenAPI Specification](https://lifetracker-adfrcsapexfubea8.swedencentral-01.azurewebsites.net/openapi/v1.json)
>   - [Health Check](https://lifetracker-adfrcsapexfubea8.swedencentral-01.azurewebsites.net/health)
> - Staging (less filled DB): 
>   - https://lifetracker-staging.azurewebsites.net/ 
>   - [Health Check](https://lifetracker-staging.azurewebsites.net/health)
>
> Local: `docker compose up --build -d` http://localhost:5071/scalar (Frontend hasn't been included into docker compose yet, currently just with the CD pipeline for the Azure deploy)

# AI Insights Assistant (SQL-backed RAG — Garmin, Climate & Weather)

#### *WIP & more data integrations coming: ActivityWatch, PC Hardware Telemetry*

Ask natural-language questions across **Garmin**, **RoomClimate**, and **Buienradar** history (`POST /api/assistant/ask`, up to 180 days per query, default last 30 days; `GET /api/assistant/oldest-date` for available history bounds) with clickable day-view citations (`citations` + `citationDetails`) back to the dashboard. Phase 1 covers these three streams; expanding it to additional data sources (such as ActivityWatch and Cronometer) is in progress.

- **No vector search in Phase 1:** ~365 daily summaries/year (`DailySummary` cached for past days, computed live for today) fit directly in one prompt via SQL date filtering, avoiding unnecessary `pgvector` infrastructure. C# pre-computes an exact `min`/`avg`/`max` range rollup before calling the model so arithmetic isn't left to the LLM.
- **Cloud model & ZDR privacy controls:** Calls **OpenRouter** (`deepseek/deepseek-v4.1-flash-1017`, configurable via `OpenRouter:Model`) with `provider: { data_collection: "deny", zdr: true }`, `reasoning: { enabled: false }`, and `max_tokens: 600` (disabling reasoning prevents thinking tokens from exhausting the 600-token cap and returning empty responses). Routing strictly through Zero Data Retention (ZDR) endpoints with data collection denied avoids prompt logging/training on personal health & climate telemetry. Rate limited (`5/hour` per IP) in `Demo` mode. ActivityWatch and Cronometer are intentionally excluded from Phase 1.
- **ActivityWatch (not yet integrated into the Assistant):** ActivityWatch is **not** wired into the AI Insights Assistant yet (Phase 1 only queries Garmin, RoomClimate, and Buienradar). When added later, cloud prompts will stay scoped to aggregated **executable/app names and time durations** (e.g., `Code.exe: 3h20m`, active/AFK totals) — **never** raw window titles, browser URLs, or file paths, which stay local-only or restricted to the local model.
- **Planned local model (full-privacy option):** Local Ollama / OpenAI-compatible `/v1/` endpoints are planned as a configurable zero-cloud alternative (e.g., `gemma4:12b` for 16 GB VRAM, or lower-VRAM `gemma4:e4b` / `gemma4:e2b` with explicit `num_ctx`). With a local model, prompt assembly, inference, and personal telemetry stay 100% on your own machine—no external LLM gateway, no third-party retention risk, and safe for sensitive streams like full ActivityWatch details.

# Grocery Receipt Scanning (still early WIP)

Snap a photo of a grocery receipt and LifeTracker turns it into recognized line items matched against Cronometer/NCCDB foods, with nutrients reported **per 100 g** (not receipt totals or amount eaten). Deposit and non-food lines are skipped, and each match is a candidate to review before use — nothing is written to a Cronometer diary.

**How the vision extraction works.** The bridge sends the photo to a vision model through **OpenRouter**, defaulting to **`google/gemini-3.8-flash`** — a cheap, vision-capable model that supports strict structured output. It runs as a single call against a JSON schema rather than OCR-then-parse, because the layout is what tells a discount apart from a `2 x 1.99` line. The prompt keeps receipt text verbatim (abbreviations intact), uses only stated weights or package sizes, flags unreadable lines as ambiguous with lower confidence, and forbids inventing items. The model id is overridable via `RECEIPT_SCAN_MODEL` for A/B testing.

**Micro- and macronutrients.** After extraction, each item is searched against Cronometer foods and the best candidates get full per-100 g nutrient profiles from Cronometer's mobile API (NCCDB values where available). Candidates carry up to 10 food matches because Dutch receipt lines are ambiguous abbreviations, and the response serves both a simple macronutrient view and the detailed full nutrient list, including vitamins and minerals when the source food provides them. Results are cached by food id.

Scans are admitted at **3 per rolling hour and 15 per rolling 24 hours** per API instance; over-limit requests get `429` with `Retry-After`. Setup and endpoint details are in [Receipt Scanning & Nutrition](#receipt-scanning--nutrition-optional).

# Frontend


Separate repo: [0xNullVOID0/LifeTracker-Frontend](https://github.com/0xNullVOID0/LifeTracker-Frontend) — SPA with React + TypeScript and Vite, frontend that plugs into LifeTracker's .NET API

> [!IMPORTANT]
> **Can still be subject to major changes** in design, layout and functionality.

<img alt="Frontend dashboard" src="Home.png" />
<img width="1186" height="1267" alt="Inside/outside climate dashboard" src="inside-out.png" />

### Assistant demo

Ask questions across your Garmin, RoomClimate, and Buienradar history and jump to the cited days:

1. Open **Assistant** (`/assistant`) and pick a range — **Last 7 days**, **30**, **90**, or **180**, or set custom start/end dates.
2. Ask a question — e.g. *"What were my average sleep duration, lowest HRV, and peak indoor CO2 in this range?"* or *"On days where peak indoor CO2 exceeded 1200 ppm, how did my sleep and overnight HRV compare?"*
3. Each answer lists **Cited days**; click one to open that day on **Home** (`?date=YYYY-MM-DD&range=day`).

```
![Assistant demo](docs/assistant-demo.gif)
```

Replace `docs/assistant-demo.gif` with a short recording of a few prompts and clicking the cited-day links. The form is disabled in demo mode; the video should use real data.

# System Architecture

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

The SPA and Scalar use JWTs to call the API. The ESP32 uses a device key to send climate readings through Azure Functions. The API uses EF Core and SQL aggregation for Postgres, API keys for both bridges, and reads Buienradar and ActivityWatch directly. The Garmin Bridge fetches data using OAuth. The API sends Assistant prompts to OpenRouter with ZDR. The Cronometer Bridge uses OpenRouter for receipt vision and Cronometer for food search and nutrition.

## Stack

| Component       | What it is                                                                                                           |
|-----------------|----------------------------------------------------------------------------------------------------------------------|
| LifeTracker API | ASP.NET 10 Core Web API(Minimal APIs), JWT for Auth, OpenAPI / Scalar with prefilled JWT Bearer for dev and demo     |
| PostgreSQL 18   | Centralized database (Compose + Azure Flexible Server). Golden record of all integrations. EF Core + migrate-on-boot |
| Garmin bridge   | Python FastAPI + `garminconnect`(unofficial library). Tokens on a Docker volume. Shared API key for Auth with the .NET client |
| ESP32 + SCD40   | Pushes CO₂ / temp / humidity to `POST /api/room-climate`                                                             |
| ActivityWatch   | Desktop activity tracker integration from your/user's local AW server                                                |
| Buienradar      | Pulls and stores feed of the Heino weather station (hardcoded for now)                                               |
| Azure           | App Service (Linux container) + Azure Database for PostgreSQL 18, HTTPS at the reverse proxy                    |
| GitHub Actions  | CI: .NET build + unit tests + High/Critical NuGet vulnerability gate + EF migration drift check, Python bridge `pytest` matrix, Docker build; on `master`: ACR push, staging deploy + `/health` probe, manual production gate |

Compose runs **API + Postgres**. The Python Garmin Bridge is a Docker Compose **profile** (`garmin`), not part of the default Demo stack. Port **9002 is not published** on the default compose file; the API reaches the bridge on the Docker network. `docker-compose.override.yml` is for local poking at the sidecar. 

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

Bridge health is then on the container network (`http://garmin:9002/health`). Only bind 9002 on the host if you use the override file.

Run the API from Visual Studio: start `db` (and the bridge profile if you need sync), then copy `LifeTracker/appsettings.Development.example.json` to `LifeTracker/appsettings.Development.json` (gitignored) or set `JWT:Key` / `JWT:Password` in user secrets. `appsettings.json` leaves them empty on purpose.

### Receipt Scanning & Nutrition (optional)

In Scalar, use `POST /api/cronometer/receipts/scan/nutrition` with a JWT bearer token and a multipart file field named `photo`. The bridge sends the photo to OpenRouter to extract receipt details and line items, then looks up food matches and nutrient profiles in Cronometer.

- The response includes receipt metadata, recognized items with food candidates, and skipped lines such as bottle deposits. Candidates include nutrient amounts and units on a **per-100 g basis**, not totals for the receipt or the amount eaten. Review the match before using the values; the endpoint does not write to a Cronometer diary.
- The bridge uses up to two searches per item, with the item name first and a store-specific spelling or receipt-text fallback when available. Known items can bypass search; for example, `AH WATER KZH` maps directly to NCCDB's `Sparkling Water, Unsweetened` (`463578`).
- The API admits **3 scans per rolling hour and 15 per rolling 24 hours**, shared across callers on each API instance. Over-limit requests return `429 Too Many Requests` with `Retry-After` in seconds. An admitted scan counts even if the bridge fails; the quota resets on API restart and is not shared across replicas.

**Local Docker Compose**

Set `CRONOMETER_USERNAME`, `CRONOMETER_PASSWORD`, and `OPENROUTER_API_KEY` in `LifeTracker/Bridges/cronometer/.env` using the sidecar's `.env.example` as a reference. Set `CRONOMETER_BRIDGE_API_KEY` in the root `.env` to override the shared Compose demo key.

```bash
docker compose --profile cronometer up --build -d
```

Port 9003 stays private unless you use the local override. Compose checks sidecar liveness at `/cronometer/health`; that check does not contact the providers.

For a host-run .NET API, use the local Compose override to publish 9003 on loopback. Set the same shared key in .NET user secrets as `CronometerBridge:ApiKey`; Development already defaults to the demo key.

**Azure App Service**

The deployment image runs the API and the Python bridge in the same container. Set `APIs__Cronometer=http://127.0.0.1:9003/cronometer/`. Set `CronometerBridge__ApiKey` and `CRONOMETER_BRIDGE_API_KEY` to the same generated secret, and add `CRONOMETER_USERNAME`, `CRONOMETER_PASSWORD`, and `OPENROUTER_API_KEY` as App Service environment variables. Do not use the demo bridge key on a public host. The bridge restarts independently if it crashes, so the site can stay up while scans are unavailable.

## Deployment

| Tier | What | Where | How it's deployed |
|---|---|---|---|
| Local | API + PostgreSQL + optional Garmin & Cronometer bridge | `docker compose up --build -d` TODO profile with everything | `http://localhost:5071/scalar` (SPA Frontend image in local Docker isn't setup yet) |
| Staging | Separate App Service and DB, shared B1 plan | lifetracker-staging.azurewebsites.net | GitHub Actions deploys the verified release image after `.NET`, bridge, and Compose checks pass |
| Production | Main App Service and DB with Cronometer bridge | https://lifetracker-adfrcsapexfubea8.swedencentral-01.azurewebsites.net/ | Manual only: run the workflow on `master` with `promote_production`, gated by the `production` environment approval |

Staging and Production enforce HTTPS with HTTPS Only enabled and HTTP redirects to HTTPS with `301`, and `https://lifetracker-staging.azurewebsites.net/health` returns `200 Healthy`.

Because both Azure apps share one B1 App Service Plan, staging traffic competes with prod for CPU/memory which shouldn't be a problem with such minimal traffic, isolated staging would need a second plan (extra cost). Both databases sit on the same PostgreSQL Flexible Server (`pg-lifetracker-prod`) under separate names (`lifetracker` / `lifetracker_staging`)

The CI/CD workflow builds one image per push, tagged with the backend and frontend commit hashes, and deploys that exact tag to staging. Every push to `master` deploys to staging and smoke-tests `/health`. Production deployment needs manual approval to start its workflow run which deploys the same staging tested tag.

**Data & Privacy Scope (Azure Demo vs. Local)**

Both Azure **Staging** and **Production** intentionally run in `Demo` mode and only hold seeded data plus small, non-sensitive slices of real data (a 1-week Garmin slice and room climate history, with ActivityWatch disabled). Full personal history (complete Garmin data, ActivityWatch window titles, and private receipts) stays local-only rather than being exposed publicly online.

**Cache & Privacy**

Search results and nutrient profiles are cached separately under `CRONOMETER_DATA_DIR/cache` (or `CRONOMETER_CACHE_DIR`). Entries do not expire by default, but each cache has a size cap. The bridge also saves the original photo and enriched JSON for successful scans under `CRONOMETER_DATA_DIR/logs` (or `CRONOMETER_LOG_DIR`) and logs cache hits and misses. Receipt artifacts may contain personal data and are not automatically pruned. In Compose, the default data directory is `/data/cronometer-mcp` on the `cronometer_sessions` volume; use `docker compose logs cronometer` for runtime logs. In Azure it is `/home/data/cronometer`; persistence across restarts depends on App Service storage being enabled.

## Security & Auth

| Who                             | How                                                                                                                                               |
|---------------------------------|---------------------------------------------------------------------------------------------------------------------------------------------------|
| User / Scalar                   | JWT Bearer (HS256). Prefilled in Scalar for Demo and Development; otherwise `POST /api/auth/token` with `{ "password": "<JWT:Password>" }`        |
| .NET → Python bridges           | Shared `X-API-Key` (`GarminBridge__ApiKey` / `CronometerBridge__ApiKey`) checked with `hmac.compare_digest` in `bridges_common`                  |
| ESP32                           | `X-Device-ID` + `X-API-Key` (no JWT) via `DeviceKeyFilter`                                                                                        |
| Hybrid Climate Export           | Opt-in `X-Assistant-Climate-Key` (`AssistantClimate:ExportApiKey`); returns `404` when unconfigured and `401` on mismatch                       |
| Anonymous / Unauthorized routes | `/`, `/health` (Postgres readiness), `/health/live` (liveness), OpenAPI / Scalar, `POST /api/auth/token`, `POST /api/room-climate` (device headers required) |

- **Constant-time secret checks & key hygiene:** Passwords, device keys, and climate export keys are compared via SHA-256 hash-first `CryptographicOperations.FixedTimeEquals` (`PasswordVerifier`) in `.NET` and the Azure Function (`Esp32Ingest`), and `hmac.compare_digest` in Python (`bridges_common`). Secrets (`JWT:Key`, `JWT:Password`, `OpenRouter:ApiKey`, bridge keys) are excluded from committed `appsettings.json` and loaded via environment variables, user secrets, or gitignored `appsettings.Development.json`.
- **Rate limiting & request bounds:** `POST /api/auth/token` (`5/min` per IP), `POST /api/assistant/ask` and climate export (`10/min` per IP, 500-char question cap, 180-day max window), and `POST /api/cronometer/receipts/scan/nutrition` (`3/hour` and `15/24h` per API instance).
- **Transport & outbound HTTP hardening:** Azure App Service enforces HTTPS-only with `ForwardedHeadersOptions`; `ProductionClimateClient` requires an `https://` origin, disables redirects (`AllowAutoRedirect = false`), and redacts `X-Assistant-Climate-Key` from HTTP client logs.
- **Demo isolation & AI privacy:** Azure Staging and Production run in `Demo` mode (`503` on `/api/assistant/*`, `/api/activity-watch/*`, and `/api/room-climate` ingest) with no full personal history exposed online. Assistant calls route through OpenRouter with `provider: { data_collection: "deny", zdr: true }`.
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
| POST | `/api/garmin/sync/range?start=...&end=...` |
| POST | `/api/garmin/sync/backfill?days=14&end=YYYY-MM-DD` | Queues a background sync. Omit `end` to use today. Returns `202` with a status URL in `Location`. |
| GET | `/api/garmin/sync/backfill/{id}` | Latest backfill status, counts, and next date. Job status is held in memory. |

Dated(date param) Garmin endpoints use a neat shared routing abstraction pipeline (`DateQueryFilter` + `MapGarminGet` / `MapGarminPost`(with `EnsureBridgeAvailable` as well)) to eliminate a lot of boilerplate handler duplication.

`GarminDay` is a composite / response type, not a table. Heart / stress / sleep / HRV are separate rows joined on `Date`.

**Everything else**

| Method | Path | Notes |
| --- | --- | --- |
| GET/POST | `/api/buienradar` | GET from DB, POST pulls the feed |
| POST | `/api/room-climate` | ESP32 ingest |
| GET/POST | `/api/activity-watch` | GET from DB; `POST /sync/all` and `/sync/new` need local AW |
| POST | `/api/cronometer/receipts/scan/nutrition` | JWT + multipart `photo`; returns food matches and per-100 g nutrients |
| GET | `/api/assistant/oldest-date` | JWT; earliest available summary date + `maxWindowDays`; disabled in Demo |
| GET | `/api/assistant/climate-summaries` (+ `/oldest-date`) | Opt-in export key (`AssistantClimate:ExportApiKey`); server-to-server climate read for local Assistant |
| POST | `/api/assistant/ask` | JWT + `{ question, start?, end? }` (max 180 days); returns answer, citations, `citationDetails`, `climateSource`; disabled in Demo |

Complete overview of all routes with OpenAPI documentation are in Scalar.

## Project Structure

```text
LifeTracker.slnx
docker-compose.yml
docker-compose.override.yml          # local-only; host-bind the bridge
├── LifeTracker/                     # .NET 10 API
│   ├── Extensions/                  # ServiceCollection + WebApplication startup wiring
│   ├── Endpoints/                   # Minimal API groups + Garmin route helpers
│   ├── Filters/                     # DateQueryFilter, DeviceKeyFilter
│   ├── DTOs/                        # Data Transfer Objects shaping external API payloads
│   ├── Entities/                    # EF Core database models mapped to PostgreSQL
│   ├── Services/                    # Core business and persistence logic
│   ├── Bridges/
│   │   ├── bridges_common/          # Shared Python request logging and API-key auth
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
| **DTO** (`LifeTracker/DTOs`) | *Their* JSON (Garmin Connect, Buienradar feed, ActivityWatch, Cronometer) plus inbound ESP32 ingest (`RoomClimateMeasurementDTO`). Used only while ingesting/mapping. |
| **Entity** (`LifeTracker/Entities`) | *Our* golden record: trimmed, named, and typed the way it is stored. GET routes return these. Scalar's schemas are those types serialized to JSON. |



## Tests

```bash
# .NET (excludes live Buienradar tests; PostgreSQL tests need a disposable DB
# pointed to by LIFETRACKER_PG_TEST_CONNECTION and otherwise skip)
dotnet test LifeTracker.slnx --filter "Category!=Integration"

# From each bridge directory (garmin and cronometer)
uv sync --locked --python 3.12 --group dev
uv run --no-sync pytest -q
```

CI runs on pull requests, pushes to `master`, and manual dispatches:
- **`dotnet-ci`**: Builds, runs `.NET` tests (`--filter "Category!=Integration"`), fails on `High`/`Critical` vulnerable NuGet packages (`dotnet list ... --vulnerable --include-transitive`), and checks EF model/migration drift.
- **`bridge-tests`**: Runs both bridges' locked `pytest` suites without external login credentials.
- **`docker-build`**: Builds the API image with a stub frontend to validate the `Dockerfile` on PRs.
- **`release-image`, `deploy-staging`, `deploy-production`**: Non-PR runs on `master` only (after `dotnet-ci`, `bridge-tests`, and `docker-build` pass). Builds once with the real SPA, deploys to staging and probes `/health` (DB readiness), then waits for manual approval to deploy the same tag to production.
- **`integration.yml`**: Runs live-network Buienradar tests nightly and on demand, outside the release gate.

### Why only Buienradar runs live in `integration.yml`

Nightly live-network tests are scoped to **public, free, read-only, stateless** APIs where schema drift or upstream downtime is worth catching automatically:

| Integration | Live in `integration.yml`? | Why |
| --- | --- | --- |
| **Buienradar** | Yes (`Category=Integration`) | Public, unauthenticated JSON feed, free and read-only—catches upstream schema changes outside the PR/release gate. |
| **Garmin** | No (mocked in CI) | Personal credentials + expiring OAuth/MFA/Cloudflare checks; running from GitHub datacenter IPs risks account locks and exposes personal secrets. |
| **Cronometer** | No (mocked in CI) | Personal login + unofficial GWT/CSRF protocol; datacenter IPs trigger blocks and risk locking the account. |
| **OpenRouter** | No (stubbed in CI) | Paid API key and non-deterministic LLM output; verified via mocked `HttpMessageHandler` tests in CI and manual/on-demand eval runs (`docs/assistant-eval-set.md`). |

`WebApplicationFactory` tests use in-memory EF, a test JWT, and a stub `HttpMessageHandler` for the bridge. `GarminNullPayloadTests` is the regression guard for Garmin days whose summary fields (`maxStressLevel`, `maxHeartRate`, `avgHeartRate`, …) are `null`: it deserializes real-shape payloads into the nullable DTOs and maps them to entities with `NULL`s instead of throwing.

## Config

| What | Where |
| --- | --- |
| Postgres | compose / `ConnectionStrings__DefaultConnection` |
| JWT | `JWT__Key`, `JWT__Issuer`, `JWT__Audience`, `JWT__Password` |
| Bridge URL + key | `APIs__GarminConnect`, `GarminBridge__ApiKey` |
| Garmin login | `LifeTracker/Bridges/garmin/.env` (gitignored). Tokens: `garmin_tokens` volume |
| ESP32 | `ESP32__DeviceID`, `ESP32__APIkey` (names follow the options class) |
| OpenRouter (RAG / Assistant) | `OpenRouter__ApiKey` (falls back to `OPENROUTER_API_KEY`), `OpenRouter__Model` |
| `AssistantClimate__ExportApiKey` (prod), `AssistantClimate__ProductionBaseUrl` + `AssistantClimate__ProductionApiKey` (local) |

Compose Demo values are placeholders. Do not reuse them on a public host.

## Acknowledgements & Slight Roadmap

**Very specific personal platform, not a product. Unofficial Garmin & Cronometer API, personal hardware(ESP32, Garmin smartwatch), rate limits if you hammer sync and other 3rd party software like ActivityWatch required to make actual and full use of the application/platform**

- Local Compose is HTTP. Azure App Service is HTTPS.

- Timezones might not be properly aligned in every spot yet

Currently the state of the application has mostly been integrating all these different data sources and not creating much novel data or insights with yet but the first ones are starting to sprout. Local room climate measurements from SCD40 correlated/compared to Buienradar temp/humidity data overlayed on the same charts and AwakeWindow is also the first derived data point calculated from the gathered Garmin sleep data.
