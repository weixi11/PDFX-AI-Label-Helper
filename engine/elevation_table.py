from __future__ import annotations

from dataclasses import dataclass, field
from .profile import rules
from decimal import Decimal, InvalidOperation, ROUND_HALF_UP
import csv
from io import StringIO
import re


HEADER_ALIASES = {
    "floor": {"floor", "fl", "storey", "story", "levelname", "楼层"},
    "level": {"level", "elevation", "rl", "标高"},
    "height": {"height", "ht", "h", "层高"},
}

NUMERIC_RE = re.compile(r"^-?\d+(?:\.\d+)?$")
NUMERIC_FLOOR_RE = re.compile(r"(?i)^\s*(\d+)\s*/?\s*F\s*$")
BASEMENT_RE = re.compile(r"^B(\d+)(?:/?F)?$")
ALPHA_FLOOR_RE = re.compile(r"(?i)^\s*([A-Z]{1,5})\s*/?\s*F?\s*$")


@dataclass(slots=True)
class ElevationRow:
    floor_label: str
    floor_key: str
    height: str
    level: str = ""

    def height_decimal(self) -> Decimal | None:
        return _to_decimal(self.height)


@dataclass(slots=True)
class ScopeMetrics:
    scope_start_floor: str
    scope_end_floor: str
    rows: list[ElevationRow]
    scope_total_a_to_b: Decimal
    used_total_override: bool = False

    def included_floor_keys(self) -> list[str]:
        return [row.floor_key for row in self.rows]

    def is_single_floor(self) -> bool:
        return self.scope_start_floor == self.scope_end_floor

    def top_row(self) -> ElevationRow:
        return self.rows[0]

    def top_height(self) -> Decimal:
        value = self.top_row().height_decimal()
        if value is None:
            return Decimal("0")
        return value

    def top_hl_to_bottom_b(self) -> Decimal:
        return self.scope_total_a_to_b - rules.high

    def top_ll_to_bottom_b(self) -> Decimal:
        return self.scope_total_a_to_b - (self.top_height() - rules.low)

    def top_ll_to_same_hl(self) -> Decimal:
        return (self.top_height() - rules.low) - rules.high

    def anchor_hl_to_bottom_b(self, anchor_floor: str) -> Decimal | None:
        total = self.anchor_a_to_bottom_b(anchor_floor)
        if total is None:
            return None
        return total - rules.high

    def anchor_ll_to_bottom_b(self, anchor_floor: str) -> Decimal | None:
        total = self.anchor_a_to_bottom_b(anchor_floor)
        anchor = self.row_for_floor(anchor_floor)
        if total is None or anchor is None or anchor.height_decimal() is None:
            return None
        return total - (anchor.height_decimal() - rules.low)

    def anchor_ll_to_same_hl(self, anchor_floor: str) -> Decimal | None:
        anchor = self.row_for_floor(anchor_floor)
        if anchor is None or anchor.height_decimal() is None:
            return None
        return (anchor.height_decimal() - rules.low) - rules.high

    def anchor_a_to_bottom_b(self, anchor_floor: str) -> Decimal | None:
        anchor_key = normalize_floor_name(anchor_floor)
        indexes = {row.floor_key: index for index, row in enumerate(self.rows)}
        anchor_index = indexes.get(anchor_key)
        if anchor_index is None:
            return None
        return self.scope_total_a_to_b - _sum_row_heights(self.rows[:anchor_index])

    def row_for_floor(self, floor: str) -> ElevationRow | None:
        floor_key = normalize_floor_name(floor)
        return next((row for row in self.rows if row.floor_key == floor_key), None)

    def boundary_row(self, floor: str) -> ElevationRow | None:
        return self.row_for_floor(floor)

    def to_prompt_text(self) -> str:
        override_note = "manual scope total override was used" if self.used_total_override else "calculated from Height rows"
        lines = [
            "Precomputed scope metrics:",
            f"scope = {self.scope_start_floor} -> {self.scope_end_floor}",
            f"included_rows = {', '.join(self.included_floor_keys())}",
            f"scope_total_A_to_B = {format_length(self.scope_total_a_to_b)} ({override_note})",
            f"top_HL_to_bottom_B = {format_length(self.top_hl_to_bottom_b())}",
            f"top_LL_to_bottom_B = {format_length(self.top_ll_to_bottom_b())}",
            f"top_LL_to_same_HL = {format_length(self.top_ll_to_same_hl())}",
            "Use these precomputed metrics instead of doing arithmetic over the table yourself.",
        ]
        return "\n".join(lines)


@dataclass(slots=True)
class ElevationTable:
    rows: list[ElevationRow] = field(default_factory=list)

    def floor_keys(self) -> list[str]:
        return [row.floor_key for row in self.rows]

    def default_scope_start(self) -> str:
        return self.rows[-1].floor_key if self.rows else ""

    def default_scope_end(self) -> str:
        return self.rows[0].floor_key if self.rows else ""

    def to_prompt_text(self) -> str:
        if not self.rows:
            return (
                "No elevation table was provided.\n"
                "If the screenshot contains named floors or floor ranges such as 19/F or 20/F-5/F, "
                "do not infer missing floors and do not do floor-number subtraction.\n"
                "Same-floor routes may still use the supplied single-floor height. "
                "Only warn about missing rows when a selected cross-floor route actually requires them."
            )

        lines = [
            "Elevation table mode is active.",
            "Use the rows exactly in the listed order.",
            "The Height column is authoritative. The Level column is reference only.",
            "Do not infer omitted floors and do not do floor-number subtraction.",
            "Normalized rows:",
        ]
        for index, row in enumerate(self.rows, start=1):
            parts = [f"{index}. floor={row.floor_key}", f"height={row.height}"]
            if row.level:
                parts.append(f"level={row.level}")
            if row.floor_label != row.floor_key:
                parts.append(f"display={row.floor_label}")
            lines.append("; ".join(parts))
        return "\n".join(lines)

    def scope_rows(self, scope_start_floor: str, scope_end_floor: str) -> list[ElevationRow]:
        start = normalize_floor_name(scope_start_floor)
        end = normalize_floor_name(scope_end_floor)
        indexes = {row.floor_key: index for index, row in enumerate(self.rows)}
        start_index = indexes.get(start)
        end_index = indexes.get(end)
        if start_index is None or end_index is None:
            return []
        lower = min(start_index, end_index)
        upper = max(start_index, end_index)
        return self.rows[lower : upper + 1]

    def build_scope_metrics(
        self,
        scope_start_floor: str,
        scope_end_floor: str,
        scope_total_override: str = "",
    ) -> ScopeMetrics | None:
        rows = self.scope_rows(scope_start_floor, scope_end_floor)
        if not rows:
            return None
        override = _to_decimal(scope_total_override)
        if override is not None:
            total = override
            used_override = True
        else:
            total = _sum_row_heights(rows)
            used_override = False
        return ScopeMetrics(
            scope_start_floor=normalize_floor_name(scope_start_floor),
            scope_end_floor=normalize_floor_name(scope_end_floor),
            rows=rows,
            scope_total_a_to_b=total,
            used_total_override=used_override,
        )


def parse_elevation_table(text: str) -> ElevationTable:
    if not text.strip():
        return ElevationTable()

    # Quoted WPS headers may contain actual line breaks. Preserve trailing
    # empty cells so a roof elevation never becomes a storey height.
    text = text.lstrip("\ufeff")
    delimiter = "\t" if "\t" in text else "," if "," in text else None
    if delimiter:
        records = csv.reader(StringIO(text, newline=""), delimiter=delimiter)
        raw_rows = [[cell.strip() for cell in row] for row in records if any(c.strip() for c in row)]
    else:
        raw_rows = [_split_row(line) for line in text.splitlines() if line.strip()]
    if not raw_rows:
        return ElevationTable()

    header_map = _detect_header(raw_rows[0])
    has_header = bool(header_map)
    if not has_header and any(len(row) == 3 for row in raw_rows) and all(
        len(row) <= 3 and normalize_floor_name(row[0]) for row in raw_rows
    ):
        header_map = {"floor": 0, "level": 1, "height": 2}
    rows: list[ElevationRow] = []
    start_index = 1 if has_header else 0

    for raw_cells in raw_rows[start_index:]:
        row = _parse_row_with_header(raw_cells, header_map) if header_map else _parse_row_heuristically(raw_cells)
        if row is not None:
            rows.append(row)

    return ElevationTable(rows=rows)


def _split_row(line: str) -> list[str]:
    stripped = line.strip().lstrip("\ufeff")
    if "\t" in stripped:
        return [cell.strip() for cell in stripped.split("\t")]
    if "," in stripped:
        return [cell.strip() for cell in stripped.split(",")]
    if re.search(r"\s{2,}", stripped):
        return [cell.strip() for cell in re.split(r"\s{2,}", stripped)]
    return [cell.strip() for cell in stripped.split()]


def _detect_header(cells: list[str]) -> dict[str, int] | None:
    matches: dict[str, int] = {}
    for index, cell in enumerate(cells):
        normalized = _normalize_header_cell(cell)
        for name, aliases in HEADER_ALIASES.items():
            if normalized in aliases:
                matches[name] = index
                break
    if "floor" in matches and "height" in matches:
        return matches
    return None


def _normalize_header_cell(cell: str) -> str:
    name = re.sub(r'[\s"./_-]+', "", cell.lower())
    return re.sub(r"[(（](?:mpd|m|米)[)）]$", "", name)


def _parse_row_with_header(cells: list[str], header_map: dict[str, int] | None) -> ElevationRow | None:
    if not header_map:
        return None

    floor = _get_cell(cells, header_map.get("floor"))
    height = _get_cell(cells, header_map.get("height"))
    level = _get_cell(cells, header_map.get("level"))

    floor_key = normalize_floor_name(floor)
    if not floor_key or not _looks_numeric(height):
        return None
    return ElevationRow(floor_label=floor.strip(), floor_key=floor_key, height=height.strip(), level=level.strip())


def _parse_row_heuristically(cells: list[str]) -> ElevationRow | None:
    floor_index = next((index for index, cell in enumerate(cells) if normalize_floor_name(cell)), None)
    if floor_index is None:
        return None

    floor = cells[floor_index]
    floor_key = normalize_floor_name(floor)
    if not floor_key:
        return None

    numeric_after_floor = [cell.strip() for cell in cells[floor_index + 1 :] if _looks_numeric(cell)]
    if not numeric_after_floor:
        return None

    if len(numeric_after_floor) >= 2:
        level, height = numeric_after_floor[0], numeric_after_floor[1]
    else:
        level, height = "", numeric_after_floor[0]

    return ElevationRow(floor_label=floor.strip(), floor_key=floor_key, height=height, level=level)


def normalize_floor_name(value: str) -> str:
    if not value:
        return ""

    stripped = value.strip().upper().replace(".", "")
    stripped = re.sub(r"\s+", "", stripped)

    basement = BASEMENT_RE.fullmatch(stripped)
    if basement:
        return f"B{basement.group(1)}F"

    numeric_match = NUMERIC_FLOOR_RE.match(stripped)
    if numeric_match:
        return f"{numeric_match.group(1)}F"

    alpha_match = ALPHA_FLOOR_RE.match(stripped)
    if alpha_match:
        return alpha_match.group(1)

    return ""


def _looks_numeric(value: str) -> bool:
    return bool(NUMERIC_RE.match(value.strip()))


def _get_cell(cells: list[str], index: int | None) -> str:
    if index is None or index < 0 or index >= len(cells):
        return ""
    return cells[index]


def _sum_row_heights(rows: list[ElevationRow]) -> Decimal:
    total = Decimal("0")
    for row in rows:
        value = row.height_decimal()
        if value is not None:
            total += value
    return total


def _to_decimal(value: str) -> Decimal | None:
    text = str(value or "").strip()
    if not _looks_numeric(text):
        return None
    try:
        return Decimal(text)
    except InvalidOperation:
        return None


def format_length(value: Decimal) -> str:
    return f"{value.quantize(Decimal('0.001'), rounding=ROUND_HALF_UP):.3f}"
