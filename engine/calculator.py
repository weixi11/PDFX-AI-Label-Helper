from __future__ import annotations

from dataclasses import replace
from .profile import rules
from decimal import Decimal, InvalidOperation
import re

from .elevation_table import ScopeMetrics, format_length, normalize_floor_name, parse_elevation_table
from .models import AnalysisGroup, AnalysisResult


CODE_RE = re.compile(r"^(?P<system>[^/]+)/(?P<material>[^/]+)/(?P<diameter>[^/]+)/(?P<length>[^/]+)/$")
POINT_RE = re.compile(
    r"(?i)(?:(?P<floor>B?\d+\s*/?\s*F|[A-Z]{1,5}/F)\s+)?"
    r"(?<![A-Z])(?P<point>[FT]\s*/\s*[AB]|[HL]\s*/\s*L|U\s*/\s*G)(?![A-Z])"
)
DIAMETER_RE = re.compile(r"[Øø⌀Φφ]\s*(\d+(?:\.\d+)?)")
MATERIAL_RE = re.compile(
    r"(?i)(?<![A-Z0-9])(?:E\.?\s*C\.?\s*C\.?\s*I|E\.?\s*C\.?\s*I|"
    r"D\.?\s*I|C\.?\s*I|U\.?\s*P\.?\s*V\.?\s*C)\.?(?![A-Z0-9])"
)


def _normalize_material(value: str) -> str:
    material = re.sub(r"[\s.]", "", value).upper()
    if material == "ECCI":
        return "ECI"
    return material if material in {"ECI", "CI", "DI", "UPVC"} else ""


def _source_material(source: str, zone: str) -> str:
    # Keep materials on their own side of an explicit material transition.
    parts = re.split(r"(?i)\bCHANGE\s+TO\b", source)
    if len(parts) == 2:
        source = parts[1] if zone == "below" else parts[0]
    elif len(parts) > 2:
        return ""
    materials = {_normalize_material(match.group()) for match in MATERIAL_RE.finditer(source)}
    return materials.pop() if len(materials) == 1 else ""


def positive_decimal(text: str) -> Decimal | None:
    try:
        value = Decimal(text.strip())
        return value if value.is_finite() and value > 0 else None
    except (InvalidOperation, AttributeError):
        return None


def _point(endpoint: dict) -> str:
    return re.sub(r"\s+", "", endpoint.get("point", "")).upper()


def _endpoint(point: str, floor: str = "") -> dict:
    return {"point": point, "floor": floor}


def _points(source: str) -> list[dict]:
    return [_endpoint(re.sub(r"\s+", "", m["point"]).upper(), m["floor"] or "")
            for m in POINT_RE.finditer(source)]


def _segment(system: str, diameter: str, start: dict, end: dict, zone: str = "above") -> dict:
    return dict(system=system, diameter=diameter, start=start, end=end, zone=zone)


def _legacy_segments(group: AnalysisGroup, multi_floor: bool) -> list[dict]:
    """Only migrate source patterns whose separate route endpoints are unambiguous."""
    above = group.above_results or group.above_result.splitlines()
    below = group.below_results or group.below_result.splitlines()
    codes = [CODE_RE.fullmatch(code.strip()) for code in above + below]
    if not codes or any(code is None for code in codes):
        return []
    source = group.source_text
    points = _points(source)
    if re.search(r"(?i)\b(?:ENLARGE|REDUCE)\b", source):
        diameters = DIAMETER_RE.findall(source)
        if multi_floor or len(codes) != 2 or len(diameters) != 2 or len(points) != 2:
            return []
        return [_segment(codes[i]["system"], diameters[i],
                         points[0] if i == 0 else _endpoint("H/L"),
                         _endpoint("H/L") if i == 0 else points[1])
                for i in range(2)]
    vent = re.split(r"(?i)\bUP\s+AS\s+V\.?\s*P\.?", source, maxsplit=1)
    if len(vent) == 2:
        main_points, vent_points = _points(vent[0]), _points(vent[1])
        if len(codes) != 2 or len(main_points) != 2 or len(vent_points) != 1:
            return []
        start = main_points[0]
        end = dict(vent_points[0])
        if not end["floor"] and _point(end) in {"H/L", "L/L"}:
            end["floor"] = start["floor"]
        return [
            _segment(codes[0]["system"], codes[0]["diameter"], *main_points),
            _segment(codes[1]["system"], codes[1]["diameter"], start, end),
        ]
    if len(points) != 2:
        if len(points) == 1 and _point(points[0]) in {"F/A", "T/A"} and len(codes) == 1 and not below:
            return [_segment(codes[0]["system"], codes[0]["diameter"], points[0], _endpoint(""))]
        return []
    if any(_point(p) == "U/G" for p in points):
        other = next((p for p in points if _point(p) != "U/G"), None)
        if not other or _point(other) != "H/L" or len(above) != 1 or len(below) != 1:
            return []
        ll = _endpoint("L/L", other["floor"])
        return [
            _segment(codes[0]["system"], codes[0]["diameter"], other, ll),
            _segment(codes[1]["system"], codes[1]["diameter"], ll, _endpoint("U/G"), "below"),
        ]
    if len(codes) == 1 and not below:
        return [_segment(codes[0]["system"], codes[0]["diameter"], *points)]
    return []


def _offset(point: str, height: Decimal | None) -> Decimal:
    if point in {"A", "F/A", "T/A"}:
        return Decimal("0")
    if point == "H/L":
        if height is not None and height < rules.high:
            raise ValueError("层高小于 H/L 偏移")
        return rules.high
    if height is None:
        raise ValueError("缺少有效层高")
    if point in {"B", "F/B", "T/B"}:
        return height
    if point == "L/L":
        if height < rules.low:
            raise ValueError("层高小于 L/L 偏移")
        return height - rules.low
    raise ValueError(f"无法确定端点 {point or '(空)'}")


def _scope_coordinate(endpoint: dict, metrics: ScopeMetrics, default_floor: str) -> Decimal:
    point = _point(endpoint)
    # Boundary markers always belong to the selected scope, even beside an anchor.
    if point in {"F/A", "T/A"}:
        return Decimal("0")
    if point in {"F/B", "T/B"}:
        return metrics.scope_total_a_to_b
    floor = normalize_floor_name(endpoint.get("floor", "") or default_floor)
    row = metrics.row_for_floor(floor)
    if row is None:
        raise ValueError(f"楼层 {floor or '(空)'} 不在所选范围的楼层表中")
    distance_to_bottom = metrics.anchor_a_to_bottom_b(floor)
    prefix = metrics.scope_total_a_to_b - distance_to_bottom
    coordinate = prefix + _offset(point, positive_decimal(row.height))
    if coordinate < 0 or coordinate > metrics.scope_total_a_to_b:
        raise ValueError("端点超出范围总高，请核对楼层表和手动总高")
    return coordinate


def _length(segment: dict, height: Decimal | None, metrics: ScopeMetrics | None) -> tuple[Decimal, str]:
    start, end = segment.get("start", {}), segment.get("end", {})
    a, b = _point(start), _point(end)
    if segment["zone"] == "below":
        if {a, b} <= {"H/L", "L/L", "U/G"} and "U/G" in {a, b} and a != b:
            return rules.underground, f"地下固定长度 = {format_length(rules.underground)}"
        raise ValueError("地下管段端点不明确")
    if (a in {"F/A", "T/A"} and not b) or (b in {"F/A", "T/A"} and not a):
        return rules.single, f"单端 {a or b}，按项目默认长度 = {format_length(rules.single)} 米"
    if "U/G" in {a, b}:
        raise ValueError("通往 U/G 的管段需要拆分地上、地下部分")
    if a == b and not (metrics and start.get("floor") != end.get("floor")):
        raise ValueError("起终点重合")
    if metrics is not None:
        anchor = start.get("floor") or end.get("floor") or metrics.top_row().floor_key
        if {a, b} == {"H/L", "L/L"}:
            start_floor = normalize_floor_name(start.get("floor") or anchor)
            end_floor = normalize_floor_name(end.get("floor") or anchor)
            row = metrics.row_for_floor(start_floor)
            if start_floor == end_floor and row and positive_decimal(row.height) is not None:
                if positive_decimal(row.height) <= (rules.high + rules.low):
                    raise ValueError("层高不足以满足 H/L、L/L 的端点关系")
        x = _scope_coordinate(start, metrics, anchor)
        y = _scope_coordinate(end, metrics, anchor)
    else:
        # Explicit OCR floor labels never create a cross-floor scope on their own.
        if {a, b} in ({"L/L", "T/B"}, {"L/L", "F/B"}, {"L/L", "B"}):
            return rules.low, f"单层 L/L → B = {format_length(rules.low)}"
        x, y = _offset(a, height), _offset(b, height)
    value = abs(y - x)
    if value <= 0:
        raise ValueError("计算长度为零")
    if height is not None and metrics is None and height < (rules.high + rules.low) and "L/L" in {a, b}:
        raise ValueError("层高不足以满足 H/L、L/L 的端点关系")
    return value, f"|{format_length(y)} - {format_length(x)}| = {format_length(value)}"


def calculate_analysis(
    result: AnalysisResult, floor_height: str = "", elevation_table_text: str = "",
    scope_start_floor: str = "", scope_end_floor: str = "", scope_total_override: str = "",
) -> AnalysisResult:
    table = parse_elevation_table(elevation_table_text)
    selected = bool(scope_start_floor or scope_end_floor)
    metrics = table.build_scope_metrics(scope_start_floor, scope_end_floor, scope_total_override) if selected else None
    scope_error = ""
    if selected and metrics is None:
        scope_error = "所选楼层范围缺少有效楼层表"
    if metrics:
        if metrics.rows[0].floor_key != normalize_floor_name(scope_end_floor):
            scope_error = "楼层表应按从高到低排列，范围应从低层选到高层"
        elif len({row.floor_key for row in table.rows}) != len(table.rows):
            scope_error = "楼层表包含重复楼层"
        elif any(positive_decimal(row.height) is None for row in metrics.rows):
            scope_error = "楼层表包含无效层高"
    if scope_total_override.strip() and positive_decimal(scope_total_override) is None:
        scope_error = "手动范围总高必须是正数"
    height = positive_decimal(floor_height)
    groups = []
    for group in result.groups:
        segments = group.segments or _legacy_segments(group, bool(metrics and not metrics.is_single_floor()))
        warnings = list(group.warnings)
        calculations = []
        above, below = [], []
        unresolved = False
        if not segments:
            warnings.append("待确认：未取得可独立计算的管段端点，保留模型结果。")
            groups.append(replace(group, warnings=warnings, confidence="low"))
            continue
        for segment in segments:
            system = re.sub(r"[\s.]", "", str(segment.get("system", ""))).upper()
            system = re.sub(r"-UG$", "", system)
            if not system.endswith("(R)"):
                system += "(R)"
            diameter = str(segment.get("diameter", "")).strip()
            zone = segment.get("zone", "")
            title = f"{system} / {diameter}"
            try:
                if not re.fullmatch(r"[A-Z][A-Z0-9-]*\(R\)", system) or positive_decimal(diameter) is None:
                    raise ValueError("系统或管径缺失、无效")
                if zone not in {"above", "below"}:
                    raise ValueError("未确定地上或地下")
                if scope_error:
                    raise ValueError(scope_error)
                value, formula = _length(segment, height, metrics)
                length = format_length(value)
                start, end = segment["start"], segment["end"]
                route = " → ".join(
                    f"{p.get('floor', '')} {_point(p) or '(未标注)'}".strip() for p in (start, end)
                )
                calculations.append(f"{title}：{route}\n{formula}")
            except ValueError as exc:
                unresolved = True
                warnings.append(f"待确认：{title}，{exc}。")
                length = "PENDING"
                calculations.append(f"{title}：待确认，{exc}")
            if positive_decimal(diameter) is None or not re.fullmatch(r"[A-Z][A-Z0-9-]*\(R\)", system):
                continue
            material = _normalize_material(str(segment.get("material", ""))) or _source_material(group.source_text, zone)
            if not material:
                material = rules.small if positive_decimal(diameter) <= rules.smallLimit else getattr(rules, zone)
            target = below if zone == "below" else above
            code = f"{system}{'-UG' if zone == 'below' else ''}/{material}/{diameter}/{length}/"
            target.append(code)
        if metrics and metrics.used_total_override:
            calculations.insert(0, f"范围总高采用手动值：{format_length(metrics.scope_total_a_to_b)}")
        groups.append(replace(
            group, above_results=above, below_results=below,
            above_result="\n".join(above), below_result="\n".join(below),
            warnings=list(dict.fromkeys(warnings)), calculations=calculations,
            confidence="low" if unresolved else group.confidence,
        ))
    return AnalysisResult(groups=groups, raw_text=result.raw_text)
