from __future__ import annotations

import json
from dataclasses import asdict, dataclass
from time import perf_counter, sleep
from typing import Callable

import httpx
from PIL import Image

from .elevation_table import parse_elevation_table
from .diagnostics import event, failure, register_secret, safe_endpoint
from .image_utils import image_to_data_url
from .models import AppSettings
from .parser import parse_analysis_response
from .providers import (
    ModelOption,
    base_url_format_error,
    effective_base_url,
    models_url,
    normalize_provider,
    parse_models_payload,
    request_headers,
    responses_url,
    uses_opencode_go,
)


DEFAULT_LLM_TIMEOUT_SECONDS = 180.0
CONNECT_TIMEOUT_SECONDS = 10.0
CONNECT_ATTEMPTS = 3
MODEL_LIST_TIMEOUT_SECONDS = 20.0


SYSTEM_PROMPT = """Read every pipe note in the region, in visual order. Follow the supplied rules. Return JSON only.
Use separate segments for different systems, diameters and zones. Preserve explicit materials and boundary markers.
Do not invent missing data. Provide warnings for uncertain endpoints. The client computes lengths locally.
Return strict JSON only, with this shape:
{
  "groups": [
    {
      "source_text": "...",
      "confidence": "high|medium|low",
      "warnings": ["..."],
      "above_results": ["..."],
      "below_results": [],
      "segments": [
        {"system":"WP(R)", "diameter":"100", "zone":"above", "material":"",
         "start":{"floor":"","point":"H/L"},
         "end":{"floor":"","point":"T/B"}}
      ]
    }
  ]
}
Include one entry in "segments" per independent route.
    zone must be "above" or "below"; diameter is numeric text without the diameter symbol.
    Allowed points: A, B, F/A, T/A, F/B, T/B, H/L, L/L, U/G.
    Preserve boundary markers T/A, T/B, F/A, F/B instead of replacing them with A or B.
    Only use explicit floor anchors from the note; do not invent floors from bracketed ranges.
    Leave calculated result arrays empty. No markdown.
"""


@dataclass(slots=True)
class LLMError(Exception):
    message: str

    def __str__(self) -> str:
        return self.message


def _http_client(**kwargs) -> httpx.Client:
    try:
        return httpx.Client(**kwargs)
    except (ImportError, RuntimeError) as exc:
        # HTTPX and an already-loaded HTTP Core report this differently.
        if "socksio" not in str(exc).lower():
            raise
        raise LLMError(
            "系统使用 SOCKS 代理，当前助手未加载 socksio。"
            "请在项目环境安装 httpx[socks]，然后退出并重新启动标注助手。"
        ) from exc


class LLMClient:
    def __init__(
        self, settings: AppSettings, timeout: float = DEFAULT_LLM_TIMEOUT_SECONDS,
        progress: Callable[[str], None] | None = None,
    ) -> None:
        self._settings = settings
        self._timeout = timeout
        self._progress = progress or (lambda _message: None)
        register_secret(settings.api_key)

    def analyze(
        self,
        image: Image.Image,
        rule_text: str,
        floor_height: str,
        elevation_table_text: str = "",
        upvc_override_enabled: bool = False,
        scope_start_floor: str = "",
        scope_end_floor: str = "",
        scope_total_override: str = "",
    ):
        base_url = effective_base_url(self._settings)
        if not base_url.strip():
            raise LLMError("Base URL is not configured.")
        format_error = base_url_format_error(self._settings)
        if format_error:
            raise LLMError(format_error)
        if not self._settings.api_key.strip():
            raise LLMError("API key is not configured.")
        if not self._settings.model.strip():
            raise LLMError("Model is not configured.")

        self._progress("正在处理截图")
        started = perf_counter()
        image_url = image_to_data_url(image)
        event("image_prepared", elapsed_s=round(perf_counter() - started, 3),
              original_size=list(image.size), max_side=2048,
              encoded_chars=len(image_url))
        started = perf_counter()
        user_prompt = build_user_prompt(
            rule_text,
            floor_height,
            elevation_table_text,
            upvc_override_enabled,
            scope_start_floor,
            scope_end_floor,
            scope_total_override,
        )
        event("prompt_prepared", elapsed_s=round(perf_counter() - started, 3),
              rule_chars=len(rule_text), prompt_chars=len(user_prompt),
              system_chars=len(SYSTEM_PROMPT), floor_height=floor_height,
              scope_start=scope_start_floor, scope_end=scope_end_floor)

        last_error: Exception | None = None
        for attempt in range(2):
            prompt_suffix = ""
            if attempt == 1:
                prompt_suffix = "\n\nThe previous response was not valid JSON. Return one strict JSON object only."

            body = {
                "model": self._settings.model,
                "instructions": SYSTEM_PROMPT,
                "input": [
                    {
                        "role": "user",
                        "content": [
                            {"type": "input_text", "text": user_prompt + prompt_suffix},
                            {"type": "input_image", "image_url": image_url},
                        ],
                    }
                ],
            }
            if not uses_opencode_go(self._settings):
                # OpenCode Go translates requests to each model's native API;
                # some reasoning models reject a temperature override, so let
                # the provider use its default there.
                body["temperature"] = 0

            try:
                self._progress(f"等待接口响应（第 {attempt + 1} 次）")
                started = perf_counter()
                event("request_started", attempt=attempt + 1,
                      endpoint=safe_endpoint(effective_base_url(self._settings)),
                      model=self._settings.model, timeout_s=self._timeout,
                      provider=normalize_provider(self._settings.provider))
                text = self._post_responses(body)
                event("request_finished", attempt=attempt + 1,
                      elapsed_s=round(perf_counter() - started, 3), response_chars=len(text))
                self._progress("正在解析识别结果")
                parse_started = perf_counter()
                result = parse_analysis_response(text)
                event("result_parsed", elapsed_s=round(perf_counter() - parse_started, 3),
                      groups=len(result.groups),
                      parsed=True)
                return result
            except httpx.TimeoutException as exc:
                failure("request_timeout", exc, attempt=attempt + 1,
                        elapsed_s=round(perf_counter() - started, 3))
                raise LLMError(
                    f"Model request timed out after {self._timeout:g} seconds. "
                    "Check the API endpoint, network, or service response speed."
                ) from exc
            except httpx.RequestError as exc:
                failure("request_network_error", exc, attempt=attempt + 1,
                        elapsed_s=round(perf_counter() - started, 3))
                detail = str(exc).upper()
                if "CERTIFICATE_VERIFY_FAILED" in detail:
                    message = "接口证书校验失败，请检查接口地址、系统时间和代理证书。"
                elif "SSL" in detail or "TLS" in detail:
                    message = "接口加密连接被断开。请检查系统代理节点或接口服务，再点“重新分析”。"
                elif isinstance(exc, httpx.ProxyError):
                    message = "无法连接系统代理，请检查代理软件是否正常运行。"
                else:
                    message = "接口网络连接失败，请检查网络、系统代理和接口地址。"
                raise LLMError(message) from exc
            except LLMError as exc:
                failure("request_failed", exc, attempt=attempt + 1,
                        elapsed_s=round(perf_counter() - started, 3))
                raise
            except ValueError as exc:
                failure("response_invalid", exc, attempt=attempt + 1,
                        retry=attempt == 0, elapsed_s=round(perf_counter() - started, 3))
                last_error = exc

        raise LLMError(f"Model response JSON parsing failed: {last_error}")

    def _post_responses(self, body: dict) -> str:
        url = responses_url(self._settings)
        headers = request_headers(self._settings)

        started = perf_counter()

        def received_headers(response: httpx.Response) -> None:
            event("response_headers", elapsed_s=round(perf_counter() - started, 3),
                  http_status=response.status_code)

        timeout = httpx.Timeout(self._timeout, connect=min(CONNECT_TIMEOUT_SECONDS, self._timeout))
        with _http_client(timeout=timeout, event_hooks={"response": [received_headers]}) as client:
            for connect_attempt in range(CONNECT_ATTEMPTS):
                try:
                    response = client.post(url, headers=headers, json=body)
                    break
                except (httpx.ConnectError, httpx.ConnectTimeout) as exc:
                    # Connect failures happen before a request body reaches the service.
                    # Never replay read/write failures, where the request may be billable.
                    certificate_error = "CERTIFICATE_VERIFY_FAILED" in str(exc).upper()
                    retry = connect_attempt + 1 < CONNECT_ATTEMPTS and not certificate_error
                    failure("connection_failed", exc, connect_attempt=connect_attempt + 1, retry=retry)
                    if not retry:
                        raise
                    self._progress(f"连接失败，正在重试（第 {connect_attempt + 2}/{CONNECT_ATTEMPTS} 次）")
                    sleep(0.5 * (connect_attempt + 1))
            event("http_response", elapsed_s=round(perf_counter() - started, 3),
                  http_status=response.status_code, response_bytes=len(response.content),
                  request_id=response.headers.get("x-request-id", ""),
                  server_processing_ms=response.headers.get("openai-processing-ms", ""))
            try:
                response.raise_for_status()
            except httpx.HTTPStatusError as exc:
                detail = _extract_error_text(exc.response)
                raise LLMError(
                    f"Model request failed: {detail}"
                    f"{_provider_error_hint(self._settings, exc.response.status_code, detail)}"
                ) from exc
            data = response.json()

        if isinstance(data, dict):
            usage = data.get("usage")
            event("response_metadata", status=data.get("status"),
                  model=data.get("model"), response_id=data.get("id"),
                  usage=usage if isinstance(usage, dict) else None,
                  incomplete_details=data.get("incomplete_details"))
        return _extract_responses_text(data)


def list_models(
    settings: AppSettings, timeout: float = MODEL_LIST_TIMEOUT_SECONDS,
) -> list[ModelOption]:
    """Fetch the provider's model catalog (OpenAI-shaped ``/models``)."""
    register_secret(settings.api_key)
    url_error = base_url_format_error(settings)
    if url_error:
        raise LLMError(url_error)
    url = models_url(settings)
    headers = request_headers(settings)
    started = perf_counter()
    event("model_list_started", endpoint=safe_endpoint(url),
          provider=normalize_provider(settings.provider))
    try:
        with _http_client(timeout=timeout) as client:
            response = client.get(url, headers=headers)
    except httpx.TimeoutException as exc:
        failure("model_list_timeout", exc)
        raise LLMError("获取模型列表超时，请检查网络、系统代理或接口地址。") from exc
    except httpx.RequestError as exc:
        failure("model_list_network_error", exc)
        raise LLMError("获取模型列表失败，请检查网络、系统代理或接口地址。") from exc

    event("model_list_response", elapsed_s=round(perf_counter() - started, 3),
          http_status=response.status_code)
    try:
        response.raise_for_status()
    except httpx.HTTPStatusError as exc:
        detail = _extract_error_text(exc.response)
        raise LLMError(
            f"获取模型列表失败：{detail}"
            f"{_provider_error_hint(settings, exc.response.status_code, detail)}"
        ) from exc

    try:
        payload = response.json()
    except json.JSONDecodeError as exc:
        raise LLMError("模型列表返回的不是有效 JSON，请检查 Base URL。") from exc
    options = parse_models_payload(payload)
    if not options:
        raise LLMError("模型列表为空，请检查服务商和 Base URL。")
    event("model_list_parsed", count=len(options))
    return options


def _provider_error_hint(
    settings: AppSettings, status_code: int, detail: str = "",
) -> str:
    if not uses_opencode_go(settings):
        return ""
    if status_code == 400 and "image" in detail.lower():
        return (
            "（OpenCode Go：所选模型可能不接受图片输入，请点「获取模型列表」"
            "选择标注“支持图片”的模型。）"
        )
    if status_code == 401:
        return (
            "（OpenCode Go：API Key 已失效或过期。请到 OpenCode Console 的 "
            "Account → Personal API keys 重新创建，再粘贴到设置里。）"
        )
    if status_code == 403:
        return (
            "（OpenCode Go：该 Key 所属工作区没有 Go 订阅，或当前模型受隐私区域限制。"
            "请在 OpenCode Console 检查订阅，并在 Settings → Privacy → Regions 打开对应区域；"
            "免费模型只能在 OpenCode 内使用。）"
        )
    if status_code == 404:
        return (
            "（OpenCode Go：接口路径或模型名不正确。Base URL 应为 "
            "https://opencode.ai/inference/go/openai/v1。）"
        )
    if status_code == 429:
        return (
            "（OpenCode Go：已达到 5 小时/每周/每月用量上限，"
            "请到 OpenCode Console 的 Go 页面查看剩余额度。）"
        )
    return ""


def build_user_prompt(
    rule_text: str,
    floor_height: str,
    elevation_table_text: str,
    upvc_override_enabled: bool = False,
    scope_start_floor: str = "",
    scope_end_floor: str = "",
    scope_total_override: str = "",
) -> str:
    return (
        f"Floor height input: {floor_height.strip() or '(blank)'}\n\n"
        f"Default material override: {'Force UPVC for all recognized outputs.' if upvc_override_enabled else 'Use normal material rules.'}\n\n"
        f"Current drawing floor scope:\n{build_scope_context(scope_start_floor, scope_end_floor)}\n\n"
        f"Boundary binding:\n{build_boundary_binding(scope_start_floor, scope_end_floor)}\n\n"
        f"Elevation table rows:\n{build_analysis_context(elevation_table_text)}\n\n"
        f"Manual scope total override: {scope_total_override.strip() or '(none)'}\n"
        "Floor height input is for same-floor routes only; it is never a scope total override.\n\n"
        f"Precomputed scope metrics:\n{build_scope_metrics_context(elevation_table_text, scope_start_floor, scope_end_floor, scope_total_override)}\n\n"
        f"Rule text:\n{rule_text.strip()}\n\n"
        "Analyze the screenshot and return strict JSON."
    )


def build_analysis_context(elevation_table_text: str) -> str:
    return parse_elevation_table(elevation_table_text).to_prompt_text()


def build_scope_metrics_context(
    elevation_table_text: str,
    scope_start_floor: str,
    scope_end_floor: str,
    scope_total_override: str = "",
) -> str:
    table = parse_elevation_table(elevation_table_text)
    metrics = table.build_scope_metrics(scope_start_floor, scope_end_floor, scope_total_override)
    if metrics is None:
        return "No valid selected scope metrics are available."
    return metrics.to_prompt_text()


def build_scope_context(scope_start_floor: str, scope_end_floor: str) -> str:
    start = scope_start_floor.strip()
    end = scope_end_floor.strip()
    if not _has_selected_scope(start, end):
        return (
            "scope_start_floor = (not selected)\n"
            "scope_end_floor = (not selected)\n"
            "No selected floor scope; calculate as current/same floor unless the route is explicitly underground.\n"
            "Do not infer scope from OCR text when no scope is selected, including bracketed ranges."
        )
    return (
        f"scope_start_floor = {start}\n"
        f"scope_end_floor = {end}\n"
        "The screenshot belongs to the selected floor scope only.\n"
        "Do not reinterpret the floor scope from OCR text if the user already selected it."
    )


def build_boundary_binding(scope_start_floor: str, scope_end_floor: str) -> str:
    start = scope_start_floor.strip()
    end = scope_end_floor.strip()
    if not _has_selected_scope(start, end):
        return (
            "No selected floor scope is active.\n"
            "Use same-floor binding: T/A means current-floor A and T/B means current-floor B.\n"
            "Use same-floor binding: F/A means current-floor A and F/B means current-floor B.\n"
        )
    return (f"T/A means top boundary A of the selected scope = {end} A\n"
            f"T/B means bottom boundary B of the selected scope = {start} B\n"
            "Treat explicit floor references as anchors within this scope.")

def _has_selected_scope(scope_start_floor: str, scope_end_floor: str) -> bool:
    return bool(scope_start_floor.strip() and scope_end_floor.strip())


def _extract_responses_text(data: object) -> str:
    if not isinstance(data, dict):
        raise LLMError("Model response is not a JSON object.")

    output_text = data.get("output_text")
    if isinstance(output_text, str) and output_text.strip():
        return output_text

    text_parts: list[str] = []
    output = data.get("output", [])
    if isinstance(output, list):
        for item in output:
            if not isinstance(item, dict):
                continue
            content = item.get("content", [])
            if isinstance(content, str) and content.strip():
                text_parts.append(content)
                continue
            if not isinstance(content, list):
                content = []
            for part in content:
                if not isinstance(part, dict):
                    continue
                if part.get("type") in {"output_text", "text"}:
                    text = part.get("text", "")
                    if isinstance(text, str) and text.strip():
                        text_parts.append(text)
            direct_text = item.get("text")
            if isinstance(direct_text, str) and direct_text.strip():
                text_parts.append(direct_text)

    content = "\n".join(text_parts).strip()
    if not content:
        raise LLMError("Model response does not contain output text.")
    return content


def _extract_error_text(response: httpx.Response) -> str:
    try:
        payload = response.json()
    except json.JSONDecodeError:
        return response.text.strip() or f"HTTP {response.status_code}"

    if isinstance(payload, dict):
        if isinstance(payload.get("error"), dict):
            return str(payload["error"].get("message", "")).strip() or f"HTTP {response.status_code}"
        return json.dumps(payload, ensure_ascii=False)

    return response.text.strip() or f"HTTP {response.status_code}"
