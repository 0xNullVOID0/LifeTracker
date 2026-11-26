FROM python:3.12-slim

WORKDIR /app

# install uv
COPY --from=ghcr.io/astral-sh/uv:latest /uv /usr/local/bin/uv

# project metadata
COPY pyproject.toml uv.lock ./

RUN uv sync --frozen --no-dev

# app source
COPY . .

# for storing the GWT session cookies
ENV CRONOMETER_DATA_DIR=/data/cronometer-mcp
RUN mkdir -p /data/cronometer-mcp

EXPOSE 9003

CMD ["/app/.venv/bin/uvicorn", "cronometer_connector:app", "--host", "0.0.0.0", "--port", "9003"]
