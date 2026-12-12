from __future__ import annotations

import json
import re

from .models import AnalysisGroup, AnalysisResult


JSON_BLOCK_RE = re.compile(r"\{[\s\S]*\}")


def parse_analysis_response(text: str) -> AnalysisResult:
    payload = _extract_json(text)
    groups_raw = payload.get("groups", [])
    groups: list[AnalysisGroup] = []
    if isinstance(groups_raw, list):
        for item in groups_raw:
            if not isinstance(item, dict):
                continue
            warnings = item.get("warnings", [])
            if not isinstance(warnings, list):
                warnings = [str(warnings)]
            above_results = _normalize_result_list(item.get("above_results"), item.get("above_result", ""))
            below_results = _normalize_result_list(item.get("below_results"), item.get("below_result", ""))
            groups.append(
                AnalysisGroup(
                    source_text=str(item.get("source_text", "")),
                    confidence=_normalize_confidence(item.get("confidence")),
                    warnings=[str(x) for x in warnings if str(x).strip()],
                    above_result="\n".join(above_results),
                    below_result="\n".join(below_results),
                    above_results=above_results,
                    below_results=below_results,
                    segments=_normalize_segments(item.get("segments")),
                )
            )
    return AnalysisResult(groups=groups, raw_text=text)


def _normalize_segments(value: object) -> list[dict]:
    if not isinstance(value, list):
        return []
    segments = []
    for item in value:
        if not isinstance(item, dict):
            continue
        segment = {key: str(item.get(key) or "").strip()
                   for key in ("system", "diameter", "zone", "material")}
        for key in ("start", "end"):
            endpoint = item.get(key)
            segment[key] = {
                field: str(endpoint.get(field) or "").strip() if isinstance(endpoint, dict) else ""
                for field in ("floor", "point")
            }
        segments.append(segment)
    return segments


def _extract_json(text: str) -> dict:
    stripped = text.strip()
    try:
        data = json.loads(stripped)
        if isinstance(data, dict):
            return data
    except json.JSONDecodeError:
        pass

    match = JSON_BLOCK_RE.search(text)
    if not match:
        raise ValueError("No JSON object found in model response.")
    data = json.loads(match.group(0))
    if not isinstance(data, dict):
        raise ValueError("Model response JSON must be an object.")
    return data


def _normalize_confidence(value: object) -> str:
    text = str(value or "").strip().lower()
    if text in {"high", "medium", "low"}:
        return text
    return "low"


def _normalize_result_list(value: object, fallback: object) -> list[str]:
    if isinstance(value, list):
        return [str(item).strip() for item in value if str(item).strip()]
    text = str(value if value is not None else fallback or "").strip()
    if not text:
        fallback_text = str(fallback or "").strip()
        if not fallback_text:
            return []
        text = fallback_text
    return [line.strip() for line in text.splitlines() if line.strip()]
