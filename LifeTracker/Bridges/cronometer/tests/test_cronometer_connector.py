import os
import tempfile
from importlib import reload

from fastapi.testclient import TestClient

# Keep access-log files out of the source tree when the connector is imported below
os.environ.setdefault("BRIDGE_LOG_DIR", tempfile.mkdtemp(prefix="cronometer-bridge-logs-"))


def _client_with_key(api_key: str) -> TestClient:
    """Import the connector fresh so module-level BRIDGE_API_KEY reflects the env we set."""
    os.environ["CRONOMETER_BRIDGE_API_KEY"] = api_key
    import cronometer_connector
    reload(cronometer_connector)
    return TestClient(cronometer_connector.app)


def test_health_returns_ok():
    # healthcheck must not require credentials — docker probes it in the container
    client = _client_with_key("")
    res = client.get("/cronometer/health")
    assert res.status_code == 200
    assert res.json() == {"status": "ok"}


def test_receipts_scan_unconfigured_key_is_500():
    client = _client_with_key("")
    files = {"photo": ("x.jpg", b"fake", "image/jpeg")}
    res = client.post("/cronometer/receipts/scan/nutrition", files=files)
    assert res.status_code == 500


def test_receipts_scan_wrong_key_is_401():
    client = _client_with_key("secret")
    files = {"photo": ("x.jpg", b"fake", "image/jpeg")}
    res = client.post("/cronometer/receipts/scan/nutrition", files=files, headers={"X-API-Key": "nope"})
    assert res.status_code == 401


def test_request_logging_console_one_line_file_full_response(tmp_path, monkeypatch, caplog):
    """Console gets one summary line; the response body only goes to the daily file."""
    import logging

    from bridges_common import request_logging

    monkeypatch.setenv("BRIDGE_LOG_DIR", str(tmp_path))
    file_logger = logging.getLogger(request_logging.file_logger_name("cronometer_bridge.access"))
    for handler in list(file_logger.handlers):
        file_logger.removeHandler(handler)
        handler.close()
    request_logging.configure_file_logging("cronometer_bridge.access")

    client = _client_with_key("secret")
    files = {"photo": ("x.jpg", b"fake", "image/jpeg")}
    with caplog.at_level(logging.INFO, logger="cronometer_bridge.access"):
        res = client.post("/cronometer/receipts/scan/nutrition", files=files,
                          headers={"X-API-Key": "nope"})

    assert res.status_code == 401

    console = [r.getMessage() for r in caplog.records if r.name == "cronometer_bridge.access"]
    assert any("[BRIDGE] POST /cronometer/receipts/scan/nutrition -> 401" in m for m in console)
    assert all("\n" not in m and "res body" not in m for m in console)

    text = next(tmp_path.glob("requests-*.log")).read_text(encoding="utf-8")
    assert 'res body: {"detail":"Invalid API key"}' in text
    req_headers = text.split("req headers:")[1].split("res headers:")[0]
    assert "x-api-key: <redacted>" in req_headers
    assert "nope" not in req_headers


def test_health_request_is_not_logged(caplog):
    """Docker probes /cronometer/health every 5s; those must stay out of the request log."""
    import logging

    client = _client_with_key("secret")
    with caplog.at_level(logging.INFO, logger="cronometer_bridge.access"):
        res = client.get("/cronometer/health")

    assert res.status_code == 200
    assert not [r for r in caplog.records if r.name == "cronometer_bridge.access"]


def test_request_logging_binary_body_is_sized_not_dumped(tmp_path, monkeypatch):
    """Receipt uploads are binary; the file log must not dump raw image bytes (and the console has no body at all)."""
    import logging

    from bridges_common import request_logging

    monkeypatch.setenv("BRIDGE_LOG_DIR", str(tmp_path))
    file_logger = logging.getLogger(request_logging.file_logger_name("cronometer_bridge.access"))
    for handler in list(file_logger.handlers):
        file_logger.removeHandler(handler)
        handler.close()
    request_logging.configure_file_logging("cronometer_bridge.access")

    client = _client_with_key("")  # 500 before any scan, but the body is still logged
    client.post(
        "/cronometer/receipts/scan/nutrition",
        files={"photo": ("x.jpg", b"\xff\xd8\xff\xe0binary", "image/jpeg")},
    )

    text = next(tmp_path.glob("requests-*.log")).read_text(encoding="utf-8")
    assert "bytes binary" in text
