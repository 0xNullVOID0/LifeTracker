FROM python:3.12-slim

WORKDIR /app

# install uv
COPY --from=ghcr.io/astral-sh/uv:latest /uv /usr/local/bin/uv

# project metadata (build context is Bridges/, so paths are prefixed)
COPY cronometer/pyproject.toml cronometer/uv.lock ./

# shared package sits at ../bridges_common relative to this project
COPY bridges_common /bridges_common

RUN uv sync --frozen --no-dev

# app source
COPY cronometer/ .

# for storing the GWT session cookies
ENV CRONOMETER_DATA_DIR=/data/cronometer-mcp
RUN mkdir -p /data/cronometer-mcp

EXPOSE 9003

# --no-access-log: request_logging.py already writes full requests/responses per day
CMD ["/app/.venv/bin/uvicorn", "cronometer_connector:app", "--host", "0.0.0.0", "--port", "9003", "--no-access-log"]
