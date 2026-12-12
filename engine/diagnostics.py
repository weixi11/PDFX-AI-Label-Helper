from __future__ import annotations

from contextvars import ContextVar
from datetime import datetime
import json
import logging
from logging.handlers import RotatingFileHandler
from pathlib import Path
import re
import tempfile
import threading
import traceback
from urllib.parse import urlsplit

import os
APP_DIR = Path(os.environ.get("AIANNOTATION_DATA_DIR", "."))


LOG_DIR = APP_DIR / "logs"
_logger = logging.getLogger("pdfx_label_helper.diagnostics")
_logger.setLevel(logging.INFO)
_logger.propagate = False
_lock = threading.RLock()
_secrets: set[str] = set()
analysis_id: ContextVar[str] = ContextVar("analysis_id", default="-")


def register_secret(value: str) -> None:
    if value.strip():
        with _lock:
            _secrets.add(value)


def _clean(value):
    if isinstance(value, str):
        with _lock:
            secrets = sorted(_secrets, key=len, reverse=True)
        for secret in secrets:
            value = value.replace(secret, "[REDACTED]")
        value = re.sub(r"(?i)Bearer\s+\S+", "Bearer [REDACTED]", value)
        value = re.sub(
            r"(?i)([?&](?:api_key|key|token|access_token)=)[^&\s'\"]+",
            r"\1[REDACTED]", value,
        )
        return value[:16000]
    if isinstance(value, dict):
        return {
            str(key): "[REDACTED]" if str(key).lower() in {
                "api_key", "authorization", "token", "access_token", "password"
            } else _clean(item)
            for key, item in value.items()
        }
    if isinstance(value, (list, tuple)):
        return [_clean(item) for item in value]
    if value is None or isinstance(value, (bool, int, float)):
        return value
    return _clean(str(value))


def safe_endpoint(value: str) -> str:
    try:
        parsed = urlsplit(value)
        host = parsed.hostname or ""
        if ":" in host:
            host = f"[{host}]"
        port = f":{parsed.port}" if parsed.port is not None else ""
        return f"{parsed.scheme}://{host}{port}{parsed.path}"
    except ValueError:
        return "(invalid endpoint)"


def setup_logging() -> Path | None:
    with _lock:
        if _logger.handlers:
            return Path(_logger.handlers[0].baseFilename)
        for directory in (LOG_DIR, Path(tempfile.gettempdir()) / "pdfx_label_helper_logs"):
            try:
                directory.mkdir(parents=True, exist_ok=True)
                handler = RotatingFileHandler(
                    directory / "diagnostics.log", maxBytes=5 * 1024 * 1024,
                    backupCount=4, encoding="utf-8", delay=False,
                )
                handler.setFormatter(logging.Formatter("%(message)s"))
                _logger.addHandler(handler)
                return Path(handler.baseFilename)
            except OSError:
                continue
    return None


def event(name: str, *, level: int = logging.INFO, **fields) -> None:
    if setup_logging() is None:
        return
    record = {
        "time": datetime.now().astimezone().isoformat(timespec="milliseconds"),
        "level": logging.getLevelName(level),
        "event": name,
        "analysis_id": analysis_id.get(),
        **fields,
    }
    _logger.log(level, json.dumps(_clean(record), ensure_ascii=False))


def failure(name: str, exc: BaseException, **fields) -> None:
    event(
        name, level=logging.ERROR, error_type=type(exc).__name__, error=str(exc),
        traceback="".join(traceback.format_exception(type(exc), exc, exc.__traceback__)),
        **fields,
    )
