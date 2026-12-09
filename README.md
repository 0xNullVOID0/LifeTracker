# LifeTracker

LifeTracker is a very specific personal insight and analytics platform designed to uncover interesting long term correlations across varying life data streams.

Instead of leaving personal data and metrics locked inside separate isolated "walled gardens" (smartwatch biometrics, smart home sensors, desktop activity tracking, and hardware monitors), LifeTracker unifies everything under custom database ownership to draw meaningful and interesting insights over long periods of time.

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


# Frontend


Separate repo: [0xNullVOID0/LifeTracker-Frontend](https://github.com/0xNullVOID0/LifeTracker-Frontend) — SPA with React + TypeScript and Vite, frontend that plugs into LifeTracker's .NET API

> [!IMPORTANT]
> **Can still be subject to major changes** in design, layout and functionality.

<img alt="Frontend dashboard" src="Home.png" />
<img width="1186" height="1267" alt="Inside/outside climate dashboard" src="inside-out.png" />





# System Architecture

```mermaid
flowchart LR
  Watch[Smartwatch] --> Phone[Phone] --> GC[Garmin]


  subgraph Stack["LifeTracker"]
    UI["React SPA<br/>or Scalar"]
    API[".NET API"]
    Bridge["Python Bridge"]
    DB[("Postgres 18")]
    Fn["Azure Function<br/>ESP32 ingest"]
    UI <-->|"JWT/</br>data"| API
    API -->|"sync + API key"| Bridge
    Bridge -->|"payload"| API
    API <-->|"EF Core"| DB
  end

  Bridge <-->|"fetch +<br/>OAuth"| GC
  ESP[ESP32 +</br>SCD40] -->|"climate /</br>device ID +</br>API key"| Fn
  Fn --> API
```

Smartwatch → phone → Garmin is independent. The .NET API only talks to Garmin through the Python Bridge(using the unofficial `garminconnect` library) and only on `POST /sync/*`. GETs read Postgres.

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
| GitHub Actions  | CI: .NET build + unit tests + EF migration drift check, Docker build, compose smoke; on `main`: ACR push, App Service redeploy + post-deploy health probe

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

Run the API from Visual Studio: start `db` (and the bridge profile if you need sync), set `JWT:Key` / `JWT:Password` in user secrets. `appsettings.json` leaves them empty on purpose.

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
| Local | API + PostgreSQL + optional Garmin & Cronometer bridge | `docker compose up --build -d` | `http://localhost:5071/scalar` (SPA Frontend image in local Docker isn't setup yet) |
| Staging | Separate App Service and DB, shared B1 plan | lifetracker-staging.azurewebsites.net | GitHub Actions deploys the verified release image after `.NET`, bridge, and Compose checks pass |
| Production | Main App Service and DB with Cronometer bridge | https://lifetracker-adfrcsapexfubea8.swedencentral-01.azurewebsites.net/ | Manual only: run the workflow on `master` with `promote_production`, gated by the `production` environment approval |

Staging and Production enforce HTTPS with HTTPS Only enabled and HTTP redirects to HTTPS with `301`, and `https://lifetracker-staging.azurewebsites.net/health` returns `200 Healthy`.

Because both Azure apps share one B1 App Service Plan, staging traffic competes with prod for CPU/memory which shouldn't be a problem with such minimal traffic, isolated staging would need a second plan (extra cost). Both databases sit on the same PostgreSQL Flexible Server (`pg-lifetracker-prod`) under separate names (`lifetracker` / `lifetracker_staging`)

The CI/CD workflow builds one image per push, tagged with the backend and frontend commit hashes, and deploys that exact tag to staging. Every push to `master` deploys to staging and smoke-tests `/health`. Production deployment needs manual approval to start its workflow run which deploys the same staging tested tag.

**Cache & Privacy**

Search results and nutrient profiles are cached separately under `CRONOMETER_DATA_DIR/cache` (or `CRONOMETER_CACHE_DIR`). Entries do not expire by default, but each cache has a size cap. The bridge also saves the original photo and enriched JSON for successful scans under `CRONOMETER_DATA_DIR/logs` (or `CRONOMETER_LOG_DIR`) and logs cache hits and misses. Receipt artifacts may contain personal data and are not automatically pruned. In Compose, the default data directory is `/data/cronometer-mcp` on the `cronometer_sessions` volume; use `docker compose logs cronometer` for runtime logs. In Azure it is `/home/data/cronometer`; persistence across restarts depends on App Service storage being enabled.

## Auth

| Who                             | How                                                                                                                                               |
|---------------------------------|---------------------------------------------------------------------------------------------------------------------------------------------------|
| User / Scalar                   | JWT. Already prefilled by default for demo and local dev, otherwise `POST /api/auth/token` with `{ "password": "<JWT:Password>" }`                |
| .NET → Python bridge            | Shared API key (`GarminBridge__ApiKey` / `GARMIN_BRIDGE_API_KEY`)                                                                                 
| ESP32                           | `X-Device-ID` + `X-API-Key` (no JWT).                                                                                                             | |
| Anonymous / Unauthorized routes | `/`, `/health`, OpenAPI / Scalar, `POST /api/auth/token`, `POST /api/room-climate` (device headers with `X-Device-ID` + `X-API-Key` required) |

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
| GET | `/api/garmin/day` (HR + stress required, sleep optional) |
| GET | `/api/garmin/all` |
| POST | `/api/garmin/sync/heartrate` |
| POST | `/api/garmin/sync/stress` |
| POST | `/api/garmin/sync/sleep` |
| POST | `/api/garmin/sync/day` |
| POST | `/api/garmin/sync/backfill?days=14` |

Dated(date param) Garmin endpoints use a neat shared routing abstraction pipeline (`DateQueryFilter` + `MapGarminGet` / `MapGarminPost`(with `EnsureBridgeAvailable` as well)) to eliminate a lot of boilerplate handler duplication.

`GarminDay` is a composite / response type, not a table. Heart / stress / sleep are separate rows joined on `Date`.

**Everything else**

| Method | Path | Notes |
| --- | --- | --- |
| GET/POST | `/api/buienradar` | GET from DB, POST pulls the feed |
| POST | `/api/room-climate` | ESP32 ingest |
| GET/POST | `/api/activity-watch` | GET from DB; `POST /sync/all` and `/sync/new` need local AW |
| POST | `/api/cronometer/receipts/scan/nutrition` | JWT + multipart `photo`; returns food matches and per-100 g nutrients |

Complete overview of all routes with OpenAPI documentation are in Scalar.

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



## Tests

```bash
dotnet test LifeTracker.slnx
```

CI runs the same. Integration tests use `WebApplicationFactory`: in-memory EF, test JWT, stub `HttpMessageHandler` for the bridge. Persistence tests do not call Garmin. There is a live ish Buienradar check.

Coverage is not “every status on every route.” GET `/garmin/heartrate` is the date/auth matrix; sync has a first POST test; more routes should go on a shared smoke list rather than cloned suites.

Still more tests to be written.

## Config

| What | Where |
| --- | --- |
| Postgres | compose / `ConnectionStrings__DefaultConnection` |
| JWT | `JWT__Key`, `JWT__Issuer`, `JWT__Audience`, `JWT__Password` |
| Bridge URL + key | `APIs__GarminConnect`, `GarminBridge__ApiKey` |
| Garmin login | `LifeTracker/Bridges/garmin/.env` (gitignored). Tokens: `garmin_tokens` volume |
| ESP32 | `ESP32__DeviceID`, `ESP32__APIkey` (names follow the options class) |

Compose Demo values are placeholders. Do not reuse them on a public host.

## Acknowledgements & Slight Roadmap

**Very specific personal platform, not a product. Unofficial Garmin API, personal hardware(ESP32, Garmin smartwatch), rate limits if you hammer sync and other 3rd party software like ActivityWatch required to make actual and full use of the application/platform**

- Local Compose is HTTP. Azure App Service is HTTPS.

- Timezones aren't properly aligned in every spot yet, need to do a proper overhaul and check for every component there.(WIP)

Currently the state of the application has mostly been integrating all these different data sources and not creating much novel data or insights with yet but the first ones are starting to sprout. Local room climate measurements from SCD40 correlated/compared to Buienradar temp/humidity data overlayed on the same charts and AwakeWindow is also the first derived data point calculated from the gathered Garmin sleep data.

Next: Aligning timezones across the board, Unit and integration tests for every route and more extensive ones, most existing ones are focused on Garmin right now.

