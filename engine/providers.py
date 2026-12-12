from __future__ import annotations

import json
import uuid
from dataclasses import dataclass
from pathlib import Path
from urllib.parse import urlsplit, urlunsplit

from . import __version__
from .models import AppSettings


PROVIDER_CUSTOM = "custom"
PROVIDER_OPENCODE_GO = "opencode_go"

PROVIDER_LABELS: dict[str, str] = {
    PROVIDER_CUSTOM: "自定义（OpenAI 兼容）",
    PROVIDER_OPENCODE_GO: "OpenCode Go",
}

OPENCODE_GO_BASE_URL = "https://opencode.ai/inference/go/openai/v1"
OPENCODE_GO_DEFAULT_MODEL = "deepseek-v4.1-flash"
APP_USER_AGENT = f"pdfx-label-helper/{__version__}"

# Keep the OpenCode session identifier stable across app launches so the
# provider can reuse its prompt cache for the same installation.
_SESSION_NAMESPACE = uuid.UUID("d7c4b0e2-6f3a-4c8a-9f5e-2b1c8d4a6e90")

_PROVIDER_ALIASES: dict[str, str] = {
    "custom": PROVIDER_CUSTOM,
    "": PROVIDER_CUSTOM,
    "openai": PROVIDER_CUSTOM,
    "opencode_go": PROVIDER_OPENCODE_GO,
    "opencodego": PROVIDER_OPENCODE_GO,
    "opencode": PROVIDER_OPENCODE_GO,
    "go": PROVIDER_OPENCODE_GO,
}

_ENDPOINT_SUFFIXES = ("/responses", "/chat/completions")


@dataclass(frozen=True, slots=True)
class ModelOption:
    """One entry of an OpenAI-shaped ``/models`` response."""

    id: str
    name: str = ""
    type: str = "chat"
    accepts_images: bool = False
    modalities_known: bool = False

    @property
    def is_chat(self) -> bool:
        return (self.type or "chat").strip().lower() == "chat"

    @property
    def suitable_for_screenshots(self) -> bool:
        # Screenshot analysis is only useful with image input. When the endpoint
        # does not publish modalities (many self-hosted proxies), keep the model
        # visible instead of hiding everything.
        return self.is_chat and (self.accepts_images or not self.modalities_known)


def normalize_provider(value: str | None) -> str:
    text = (value or "").strip().lower().replace("-", "_").replace(" ", "")
    return _PROVIDER_ALIASES.get(text, PROVIDER_CUSTOM)


def looks_like_opencode_go_url(value: str) -> bool:
    try:
        parsed = urlsplit((value or "").strip())
    except ValueError:
        return False
    host = (parsed.hostname or "").lower()
    path = parsed.path.replace("\\", "/").lower()
    return host == "opencode.ai" and "/inference/go" in path


def uses_opencode_go(settings: AppSettings) -> bool:
    return (
        normalize_provider(settings.provider) == PROVIDER_OPENCODE_GO
        or looks_like_opencode_go_url(settings.base_url)
    )


def normalize_opencode_go_base_url(value: str) -> str:
    text = _strip_endpoint_suffix((value or "").strip().rstrip("/"))
    if not text:
        return OPENCODE_GO_BASE_URL
    try:
        parsed = urlsplit(text)
    except ValueError:
        return text
    path = parsed.path.rstrip("/")
    host = (parsed.hostname or "").lower()
    if host != "opencode.ai":
        # A custom gateway or proxy: keep exactly what the user entered.
        return text
    lowered = path.lower()
    if not path:
        new_path = "/inference/go/openai/v1"
    elif lowered.endswith("/openai/v1"):
        new_path = path
    elif lowered.endswith("/openai"):
        new_path = f"{path}/v1"
    elif lowered.endswith("/v1") and "/inference/go" in lowered:
        new_path = f"{path[:-3]}/openai/v1"
    elif lowered.endswith("/inference/go"):
        new_path = f"{path}/openai/v1"
    elif lowered.endswith("/inference"):
        new_path = f"{path}/go/openai/v1"
    else:
        new_path = f"{path}/openai/v1"
    return urlunsplit((parsed.scheme or "https", parsed.netloc, new_path, parsed.query, ""))


def effective_base_url(settings: AppSettings) -> str:
    text = settings.base_url.strip()
    if normalize_provider(settings.provider) == PROVIDER_OPENCODE_GO or looks_like_opencode_go_url(text):
        return normalize_opencode_go_base_url(text)
    return text


def responses_url(settings: AppSettings) -> str:
    base = _strip_endpoint_suffix(effective_base_url(settings).strip().rstrip("/"))
    return _append_path(base, "/responses")


def models_url(settings: AppSettings) -> str:
    base = _strip_endpoint_suffix(effective_base_url(settings).strip().rstrip("/"))
    try:
        parsed = urlsplit(base)
        host = (parsed.hostname or "").lower()
        raw_path = parsed.path
    except ValueError:
        host = ""
        raw_path = ""
    # Official OpenCode Go keeps its catalog one level above the OpenAI-style
    # protocol path: <go root>/v1/models. A gateway mirroring /inference/go gets
    # the same treatment; other gateways use the OpenAI-compatible layout.
    if uses_opencode_go(settings) and (
        host == "opencode.ai" or "/inference/go" in raw_path.lower()
    ):
        go_root = base
        if host:
            cleaned = raw_path
            for suffix in ("/openai/v1", "/v1"):
                if cleaned.lower().endswith(suffix):
                    cleaned = cleaned[: -len(suffix)]
                    break
            go_root = urlunsplit(
                (parsed.scheme, parsed.netloc, cleaned.rstrip("/"), parsed.query, "")
            )
        return _append_path(go_root, "/v1/models")
    if raw_path.lower().rstrip("/").endswith("/v1"):
        return _append_path(base, "/models")
    return _append_path(base, "/v1/models")


def base_url_format_error(settings: AppSettings) -> str:
    base = effective_base_url(settings).strip()
    if not base:
        return ""
    try:
        parsed = urlsplit(base)
    except ValueError:
        return "Base URL 格式不正确，请检查后重试。"
    if parsed.scheme.lower() not in {"http", "https"} or not parsed.netloc:
        return "Base URL 需要以 http:// 或 https:// 开头。"
    return ""


def opencode_session_id() -> str:
    seed = f"pdfx-label-helper:{uuid.getnode():012x}"
    return "ses_" + uuid.uuid5(_SESSION_NAMESPACE, seed).hex


def request_headers(settings: AppSettings) -> dict[str, str]:
    headers = {"Content-Type": "application/json"}
    key = settings.api_key.strip()
    if key:
        headers["Authorization"] = f"Bearer {key}"
    if uses_opencode_go(settings):
        headers["User-Agent"] = APP_USER_AGENT
        headers["x-opencode-session"] = opencode_session_id()
        headers["Accept"] = "application/json"
    return headers


def parse_models_payload(payload: object) -> list[ModelOption]:
    if not isinstance(payload, dict):
        return []
    items = payload.get("data")
    if not isinstance(items, list):
        return []
    options: list[ModelOption] = []
    seen: set[str] = set()
    for item in items:
        if not isinstance(item, dict):
            continue
        model_id = str(item.get("id") or "").strip()
        if not model_id or model_id in seen:
            continue
        seen.add(model_id)
        name = str(item.get("name") or "").strip() or model_id
        model_type = str(item.get("type") or "chat").strip() or "chat"
        modalities = item.get("modalities")
        inputs = modalities.get("input") if isinstance(modalities, dict) else None
        modalities_known = isinstance(inputs, list) and bool(inputs)
        accepts_images = modalities_known and any(
            "image" in str(entry).lower() for entry in inputs
        )
        options.append(
            ModelOption(
                id=model_id,
                name=name,
                type=model_type,
                accepts_images=accepts_images,
                modalities_known=modalities_known,
            )
        )
    return options


def opencode_auth_path() -> Path:
    return Path.home() / ".local" / "share" / "opencode" / "auth.json"


def load_opencode_go_key(auth_path: Path | None = None) -> str:
    path = auth_path or opencode_auth_path()
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except FileNotFoundError as exc:
        raise FileNotFoundError(f"未找到 OpenCode 配置文件：{path}") from exc
    except OSError as exc:
        raise OSError(f"无法读取 OpenCode 配置文件：{path}") from exc
    except json.JSONDecodeError as exc:
        raise ValueError(f"OpenCode 配置文件不是有效 JSON：{path}") from exc
    if not isinstance(data, dict):
        raise ValueError(f"OpenCode 配置文件格式不正确：{path}")
    for provider in ("opencode-go", "opencode_go", "opencode"):
        entry = data.get(provider)
        if isinstance(entry, dict):
            key = str(entry.get("key") or "").strip()
            if key:
                return key
    raise ValueError("OpenCode 配置里没有 opencode-go 的 API Key，请先在 OpenCode 中登录 OpenCode Go。")


def _strip_endpoint_suffix(text: str) -> str:
    stripped = text.strip()
    if not stripped:
        return ""
    try:
        parts = urlsplit(stripped)
    except ValueError:
        return stripped
    if not parts.scheme and not parts.netloc:
        lowered = stripped.lower()
        for suffix in _ENDPOINT_SUFFIXES:
            if lowered.endswith(suffix):
                return stripped[: -len(suffix)].rstrip("/")
        return stripped
    path = parts.path
    lowered = path.lower()
    for suffix in _ENDPOINT_SUFFIXES:
        if lowered.endswith(suffix):
            path = path[: -len(suffix)].rstrip("/")
            break
    return urlunsplit((parts.scheme, parts.netloc, path, parts.query, ""))


def _append_path(base: str, suffix: str) -> str:
    """Append a path suffix without moving a query string after it."""
    if not base:
        return suffix
    try:
        parts = urlsplit(base)
    except ValueError:
        return f"{base}{suffix}"
    if not parts.scheme and not parts.netloc:
        return f"{base}{suffix}"
    path = parts.path.rstrip("/") + suffix
    return urlunsplit((parts.scheme, parts.netloc, path, parts.query, ""))
