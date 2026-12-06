"""Shared ASGI request/response logging middleware for the LifeTracker bridges.

Pure ASGI middleware so it can read and replay request bodies without the
quirks of Starlette's BaseHTTPMiddleware. Logs everything the bridge receives
and sends back.

Unlike the .NET API's RequestLoggingMiddleware (which caps response bodies at
RequestLogging:MaxBodyChars), this logs bodies in full with no truncation.
Secrets in headers (X-API-Key, Authorization, cookies) are redacted so the
configured bridge key is never written to the log.

Set BRIDGE_LOG_LEVEL=DEBUG to also emit one JSON object per request/response
for machine parsing, written to the daily file alongside the human-readable
block.

Console output is a single "[BRIDGE] METHOD path -> status (ms) from client"
line capped at ``console_max_chars``; the request/response bodies only go to
the daily files under BRIDGE_LOG_DIR (default "logs"), mirroring the .NET
API's requests-*.txt sink. Health probes are skipped via ``skip_paths`` so the
5s Docker healthchecks stay out of the log.
"""

from __future__ import annotations

import json
import logging
import os
import time
from datetime import date
from pathlib import Path

_REDACTED_HEADERS = {"x-api-key", "authorization", "proxy-authorization", "cookie", "set-cookie"}


class _DailyFileHandler(logging.FileHandler):
    """One requests-YYYY-MM-DD.log per day, reopened at midnight; keeps the newest files."""

    def __init__(self, log_dir: Path, backup_count: int = 14):
        self.log_dir = log_dir
        self.backup_count = backup_count
        self._day = date.today()
        self._prune()
        super().__init__(self._path(self._day), encoding="utf-8", delay=True)

    def _path(self, day: date) -> Path:
        return self.log_dir / f"requests-{day:%Y-%m-%d}.log"

    def _prune(self) -> None:
        # names sort chronologically because the date is zero-padded
        old = sorted(self.log_dir.glob("requests-*.log"), reverse=True)
        for path in old[self.backup_count:]:
            try:
                path.unlink()
            except OSError:
                pass

    def emit(self, record):
        today = date.today()
        if today != self._day:
            self._day = today
            self.close()  # next emit reopens at the new baseFilename
            self.baseFilename = str(self._path(today))
            self._prune()
        super().emit(record)


def file_logger_name(logger_name: str) -> str:
    """The logger that owns the daily file handler; separate so it never
    propagates the full body block to the console."""
    return f"{logger_name}.file"


def configure_file_logging(logger_name: str = "bridge.access") -> None:
    """Write full request/response blocks to daily requests-YYYY-MM-DD.log files."""
    log = logging.getLogger(file_logger_name(logger_name))
    log.setLevel(logging.DEBUG)
    log.propagate = False
    log_dir = Path(os.getenv("BRIDGE_LOG_DIR", "logs"))
    log_dir.mkdir(parents=True, exist_ok=True)

    if any(isinstance(h, _DailyFileHandler) for h in log.handlers):
        return

    handler = _DailyFileHandler(log_dir)
    handler.setFormatter(logging.Formatter("%(asctime)s %(levelname)s %(name)s %(message)s"))
    log.addHandler(handler)


def _render_headers(raw: list[tuple[bytes, bytearray]] | list[tuple[bytes, bytes]]) -> str:
    if not raw:
        return "<none>"
    parts = []
    for name, value in raw:
        key = name.decode("latin-1")
        if key.lower() in _REDACTED_HEADERS:
            parts.append(f"{key}: <redacted>")
        else:
            parts.append(f"{key}: {value.decode('latin-1')}")
    return " | ".join(parts)


def _render_body(body: bytes, content_type: str) -> str:
    if not body:
        return "<empty>"
    try:
        return body.decode("utf-8")
    except UnicodeDecodeError:
        return f"<{len(body)} bytes binary, content-type={content_type or 'unknown'}>"


class RequestLoggingMiddleware:
    """Logs a one-line summary to the console and the full request/response to the daily file."""

    def __init__(self, app, logger_name: str = "bridge.access",
                 skip_paths: set[str] | frozenset[str] = frozenset(),
                 console_max_chars: int | None = None):
        self.app = app
        self.log = logging.getLogger(logger_name)
        self.file_log = logging.getLogger(file_logger_name(logger_name))
        self.skip_paths = frozenset(skip_paths)
        self.console_max_chars = console_max_chars or int(os.getenv("BRIDGE_CONSOLE_LOG_MAX", "200"))
        self.verbose = os.getenv("BRIDGE_LOG_LEVEL", "").strip().lower() == "debug"

    async def __call__(self, scope, receive, send):
        if scope["type"] != "http" or scope.get("path") in self.skip_paths:
            await self.app(scope, receive, send)
            return

        started = time.perf_counter()

        # --- buffer the full request body, then replay it downstream ---
        body_parts: list[bytes] = []
        next_message = None
        while True:
            message = await receive()
            if message["type"] != "http.request":
                next_message = message
                break
            body_parts.append(message.get("body", b""))
            if not message.get("more_body", False):
                break
        request_body = b"".join(body_parts)

        replayed = False

        async def replay_receive():
            nonlocal replayed, next_message
            if not replayed:
                replayed = True
                return {"type": "http.request", "body": request_body, "more_body": False}
            if next_message is not None:
                message, next_message = next_message, None
                return message
            return await receive()

        # --- capture status / headers / body while still forwarding them ---
        status = 0
        response_headers = []
        response_parts: list[bytes] = []

        async def send_capture(message):
            nonlocal status, response_headers
            if message["type"] == "http.response.start":
                status = message["status"]
                response_headers = message.get("headers", [])
            elif message["type"] == "http.response.body":
                response_parts.append(message.get("body", b""))
            await send(message)

        try:
            await self.app(scope, replay_receive, send_capture)
        finally:
            elapsed_ms = (time.perf_counter() - started) * 1000
            self._log(scope, status, request_body, response_headers, b"".join(response_parts), elapsed_ms)

    def _log(self, scope, status: int, request_body, response_headers, response_body, elapsed_ms: float) -> None:
        method = scope.get("method", "?")
        path = scope.get("path", "/")
        query = scope.get("query_string", b"").decode("latin-1")
        full_path = f"{path}?{query}" if query else path
        client = scope.get("client")
        client_label = f"{client[0]}:{client[1]}" if client else "<unknown>"

        status = status or 500
        level = logging.ERROR if status >= 500 else logging.WARNING if status >= 400 else logging.INFO

        request_content_type = ""
        for name, value in scope.get("headers", []):
            if name.decode("latin-1").lower() == "content-type":
                request_content_type = value.decode("latin-1")
                break
        response_content_type = next(
            (value.decode("latin-1") for name, value in response_headers
             if name.decode("latin-1").lower() == "content-type"),
            "",
        )

        access_log = self.log
        access_log.log(level, self._summary_line(method, full_path, status, elapsed_ms, client_label))

        self.file_log.log(
            level,
            "[BRIDGE] %s %s -> %d (%.1fms) from %s\n"
            "  req headers: %s\n"
            "  req body: %s\n"
            "  res headers: %s\n"
            "  res body: %s",
            method, full_path, status, elapsed_ms, client_label,
            _render_headers(scope.get("headers", [])),
            _render_body(request_body, request_content_type),
            _render_headers(response_headers),
            _render_body(response_body, response_content_type),
        )

        if self.verbose:
            self.file_log.debug(
                json.dumps({
                    "method": method,
                    "path": full_path,
                    "status": status,
                    "duration_ms": round(elapsed_ms, 1),
                    "client": client_label,
                    "request_body": _render_body(request_body, request_content_type),
                    "response_body": _render_body(response_body, response_content_type),
                }),
            )

    def _summary_line(self, method: str, full_path: str, status: int,
                      elapsed_ms: float, client_label: str) -> str:
        """One console line, with the path trimmed so the whole line fits the cap."""
        head = f"[BRIDGE] {method} "
        tail = f" -> {status} ({elapsed_ms:.1f}ms) from {client_label}"
        budget = self.console_max_chars - len(head) - len(tail) - 3
        if budget >= 0 and len(full_path) > budget:
            full_path = full_path[:budget] + "..."
        return head + full_path + tail
