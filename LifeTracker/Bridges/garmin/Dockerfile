FROM python:3.12-slim

WORKDIR /app

# install uv
COPY --from=ghcr.io/astral-sh/uv:latest /uv /usr/local/bin/uv

# project metadata (build context is Bridges/, so paths are prefixed)
COPY garmin/pyproject.toml garmin/uv.lock ./

# shared package sits at ../bridges_common relative to this project
COPY bridges_common /bridges_common

RUN uv sync --frozen --no-dev

# app source
COPY garmin/ .

# for storing oauth token
ENV GARMIN_TOKEN_DIR=/data/garminconnect
RUN mkdir -p /data/garminconnect

EXPOSE 9002

# --no-access-log since we run our own logger
CMD ["uv", "run", "uvicorn", "garmin_connector:app", "--host", "0.0.0.0", "--port", "9002", "--no-access-log"]