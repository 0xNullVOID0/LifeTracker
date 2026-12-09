# Azure CI checks out the SPA into ./frontend and leaves FRONTEND_IMAGE at the default.
# Local compose sets FRONTEND_IMAGE=frontend-stub so the Node copy is skipped.
ARG FRONTEND_IMAGE=frontend-spa

# --- Frontend ---
FROM node:22-bookworm-slim AS frontend-spa
WORKDIR /web
COPY frontend/package.json frontend/package-lock.json ./
RUN npm ci
COPY frontend/ ./
ENV VITE_API_BASE=
ENV VITE_AZURE_API=
RUN npm run build
RUN test -f /web/dist/index.html

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS frontend-stub
WORKDIR /web
RUN mkdir -p /web/dist && printf '%s\n' \
    '<!doctype html><html lang="en"><head><meta charset="utf-8"><title>LifeTracker</title></head><body><p>SPA is not bundled in the local image. Use <a href="/scalar">/scalar</a>.</p></body></html>' \
    > /web/dist/index.html

FROM ${FRONTEND_IMAGE} AS frontend

# --- Build Stage ---
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy project file from the subfolder context and restore
COPY ["LifeTracker/LifeTracker.csproj", "LifeTracker/"]
RUN dotnet restore "LifeTracker/LifeTracker.csproj"

# Copy the rest of the source code and build
COPY . .
WORKDIR /src/LifeTracker
RUN dotnet publish "LifeTracker.csproj" -c Release -o /app/publish /p:UseAppHost=false

# --- Cronometer bridge (embedded sidecar) ---
# Same base as the runtime stage: Ubuntu noble ships Python 3.12, so the venv links to a system interpreter 
# instead of a copied tree with a mismatched OpenSSL. WORKDIR matches the runtime path so the venv shebangs stay valid.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS bridge
COPY --from=ghcr.io/astral-sh/uv:latest /uv /usr/local/bin/uv
RUN apt-get update && apt-get install -y --no-install-recommends \
    python3.12 python3.12-venv ca-certificates \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app/bridge
COPY ["LifeTracker/Bridges/cronometer/pyproject.toml", "LifeTracker/Bridges/cronometer/uv.lock", "./"]

# The lockfile pins bridges_common at ../bridges_common relative to the project
COPY LifeTracker/Bridges/bridges_common/ /app/bridges_common/
RUN uv sync --frozen --no-dev --python /usr/bin/python3.12
COPY LifeTracker/Bridges/cronometer/ ./

# --- Runtime Stage ---
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Install system dependencies required by PostgreSQL/Npgsql (like GSSAPI),
# plus Python 3.12 for the embedded Cronometer bridge.
RUN apt-get update && apt-get install -y --no-install-recommends \
    libgssapi-krb5-2 \
    python3.12 python3.12-venv \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish .
COPY --from=frontend /web/dist ./wwwroot

COPY --from=bridge /app/bridge /app/bridge

# Editable path dependency resolves here at runtime too
COPY --from=bridge /app/bridges_common /app/bridges_common
COPY ["LifeTracker/docker-entrypoint.sh", "/usr/local/bin/docker-entrypoint.sh"]

# Strip any CRLF picked up from a Windows checkout, a CRLF shebang breaks exec
RUN sed -i 's/\r$//' /usr/local/bin/docker-entrypoint.sh && chmod +x /usr/local/bin/docker-entrypoint.sh

# Cookie/cache storage for the bridge, App Service persists /home.
ENV CRONOMETER_DATA_DIR=/home/data/cronometer

# Release ID used for release specific health checks on deploy
ARG LIFETRACKER_RELEASE_ID
ENV LIFETRACKER_RELEASE_ID=$LIFETRACKER_RELEASE_ID

EXPOSE 8080

ENTRYPOINT ["/usr/local/bin/docker-entrypoint.sh"]
