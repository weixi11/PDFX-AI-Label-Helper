from __future__ import annotations

from dataclasses import dataclass, field
from pathlib import Path


@dataclass(slots=True)
class AppSettings:
    provider: str = "custom"
    base_url: str = ""
    api_key: str = ""
    model: str = ""
    reasoning_effort: str = ""
    hotkey: str = "Ctrl+Alt+Q"
    rule_file: str = ""
    elevation_table_text: str = ""
    elevation_table_enabled: bool = False
    upvc_override_enabled: bool = False
    show_type_enabled: bool = False
    show_material_enabled: bool = False
    unique_suffix_enabled: bool = False
    scope_start_floor: str = ""
    scope_end_floor: str = ""
    always_on_top: bool = False

    def normalized_rule_file(self) -> Path | None:
        value = self.rule_file.strip()
        return Path(value).expanduser() if value else None


@dataclass(slots=True)
class AnalysisGroup:
    source_text: str = ""
    confidence: str = "low"
    warnings: list[str] = field(default_factory=list)
    above_result: str = ""
    below_result: str = ""
    above_results: list[str] = field(default_factory=list)
    below_results: list[str] = field(default_factory=list)
    segments: list[dict] = field(default_factory=list)
    calculations: list[str] = field(default_factory=list)
    # Set only by local validation. Never trust a value supplied by the model.
    review_required: bool = False


@dataclass(slots=True)
class AnalysisResult:
    groups: list[AnalysisGroup] = field(default_factory=list)
    raw_text: str = ""
