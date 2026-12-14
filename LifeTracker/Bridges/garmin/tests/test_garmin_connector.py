import os
import tempfile
from importlib import reload

from fastapi.testclient import TestClient

# Keep access-log files out of the source tree when the connector is imported below
os.environ.setdefault("BRIDGE_LOG_DIR", tempfile.mkdtemp(prefix="garmin-bridge-logs-"))


def _client_with_key(api_key: str) -> TestClient:
    """Import the connector fresh so module level BRIDGE_API_KEY reflects the env set"""
    os.environ["GARMIN_BRIDGE_API_KEY"] = api_key
    import garmin_connector
    reload(garmin_connector)
    return TestClient(garmin_connector.app)


def test_health_returns_ok():
    client = _client_with_key("")
    res = client.get("/garmin/health")
    assert res.status_code == 200
    assert res.json() == {"status": "ok"}


def test_resolve_date_passes_explicit_date_through_without_host_clock_guard():
    """The .NET caller validates against the app timezone; the bridge must not reject it using UTC host date."""
    import garmin_connector

    # A far-future explicit date would have been rejected by the old date.today() guard
    assert garmin_connector.resolve_date("2999-01-01").isoformat() == "2999-01-01"


def test_stress_unconfigured_key_is_500():
    client = _client_with_key("")
    res = client.get("/garmin/stress?date=2026-09-21")
    assert res.status_code == 500


def test_stress_wrong_key_is_401():
    client = _client_with_key("secret")
    res = client.get("/garmin/stress?date=2026-09-21", headers={"X-API-Key": "nope"})
    assert res.status_code == 401


def test_request_logging_console_is_one_line_and_file_has_full_bodies(tmp_path, monkeypatch, caplog):
    """Console gets one summary line; the full request/response goes to the daily file."""
    import logging

    from bridges_common import request_logging

    monkeypatch.setenv("BRIDGE_LOG_DIR", str(tmp_path))
    file_logger = logging.getLogger(request_logging.file_logger_name("garmin_bridge.access"))
    for handler in list(file_logger.handlers):
        file_logger.removeHandler(handler)
        handler.close()
    request_logging.configure_file_logging("garmin_bridge.access")

    client = _client_with_key("secret")
    with caplog.at_level(logging.INFO, logger="garmin_bridge.access"):
        res = client.get("/garmin/stress?date=2026-09-21", headers={"X-API-Key": "nope"})

    assert res.status_code == 401

    console = [r.getMessage() for r in caplog.records if r.name == "garmin_bridge.access"]
    assert any("[BRIDGE] GET /garmin/stress?date=2026-09-21 -> 401" in m for m in console)
    
    # nothing but the one-liner reaches the console
    assert all("\n" not in m and "res body" not in m for m in console)

    # the full block, with no truncation, lands in the daily file
    text = next(tmp_path.glob("requests-*.log")).read_text(encoding="utf-8")
    assert 'res body: {"detail":"Invalid API key"}' in text
    req_headers = text.split("req headers:")[1].split("res headers:")[0]
    assert "x-api-key: <redacted>" in req_headers
    assert "nope" not in req_headers


def test_console_line_is_truncated_to_max_chars(caplog):
    import logging

    client = _client_with_key("secret")
    long_query = "x" * 500
    with caplog.at_level(logging.INFO, logger="garmin_bridge.access"):
        res = client.get(f"/garmin/stress?date=2026-09-21&pad={long_query}", headers={"X-API-Key": "nope"})

    assert res.status_code == 401
    line = next(r.getMessage() for r in caplog.records if r.name == "garmin_bridge.access")
    assert len(line) <= 200
    assert line.startswith("[BRIDGE] GET /garmin/stress?date=2026-09-21&pad=xxx")
    assert "... -> 401" in line


def test_health_request_is_not_logged(caplog):
    """Docker probes /garmin/health every 5s; those must stay out of the request log."""
    import logging

    client = _client_with_key("secret")
    with caplog.at_level(logging.INFO, logger="garmin_bridge.access"):
        res = client.get("/garmin/health")

    assert res.status_code == 200
    assert not [r for r in caplog.records if r.name == "garmin_bridge.access"]


def test_file_logging_writes_full_access_line(tmp_path, monkeypatch):
    """Access lines are also written to a daily requests-YYYY-MM-DD.log under BRIDGE_LOG_DIR."""
    import logging
    from datetime import date

    from bridges_common import request_logging

    monkeypatch.setenv("BRIDGE_LOG_DIR", str(tmp_path))
    logger_name = "test_bridge.access"
    request_logging.configure_file_logging(logger_name)
    logger = logging.getLogger(request_logging.file_logger_name(logger_name))
    logger.setLevel(logging.INFO)  # pytest puts the root logger at WARNING

    try:
        logger.info('[BRIDGE] GET /test -> 200\n  res body: {"ok":true}')
        files = sorted(tmp_path.glob("requests-*.log"))
        assert files, "no request log file written"
        assert files[0].name == f"requests-{date.today():%Y-%m-%d}.log"
        assert 'res body: {"ok":true}' in files[0].read_text(encoding="utf-8")
    finally:
        for handler in list(logger.handlers):
            logger.removeHandler(handler)
            handler.close()


def test_file_logging_rolls_at_day_change(tmp_path, monkeypatch):
    import logging
    from datetime import date, timedelta

    from bridges_common import request_logging

    monkeypatch.setenv("BRIDGE_LOG_DIR", str(tmp_path))
    logger_name = "test_bridge.rollover"
    request_logging.configure_file_logging(logger_name)
    logger = logging.getLogger(request_logging.file_logger_name(logger_name))
    logger.setLevel(logging.INFO)

    try:
        logger.info("before midnight")
        handler = next(h for h in logger.handlers if isinstance(h, request_logging._DailyFileHandler))
        handler._day = date.today() - timedelta(days=1)
        logger.info("after midnight")

        files = sorted(tmp_path.glob("requests-*.log"))
        assert len(files) == 1
        text = files[0].read_text(encoding="utf-8")
        assert "before midnight" in text
        assert "after midnight" in text
    finally:
        for handler in list(logger.handlers):
            logger.removeHandler(handler)
            handler.close()

