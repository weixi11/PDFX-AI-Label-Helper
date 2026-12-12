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
    r"(?<![A-Z])(?P<point>[FT]\s*/\s*[AB]|[HML]\s*/\s*L|U\s*/\s*G)(?![A-Z])"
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
        underground = [i for i, part in enumerate(parts) if re.search(r"(?i)\bU\s*/\s*G\b", part)]
        if len(underground) != 1:
            return ""
        index = underground[0]
        source = parts[index if zone == "below" else 1 - index]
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


def _system(segment: dict, source: str) -> str:
    system = re.sub(r"[\s.]", "", str(segment.get("system", ""))).upper()
    system = re.sub(r"(?:-UG|\(R\))+$", "", system)
    # A suffix on the main vent and a separate vent branch have different meanings.
    if rules.vp_rwp_system and system in {"VP", "VP(RWP)"}:
        note = source.upper().replace(".", "")
        if (re.search(r"(?<![A-Z])V\s*P(?![A-Z])", note)
                and re.search(r"[(（]\s*R\s*W\s*P\s*[)）]", note)
                and not re.search(r"\bUP\s+AS\b", note)):
            system = rules.vp_rwp_system
    return system + "(R)"


def _validate_routes(source: str, segments: list[dict], metrics: ScopeMetrics | None) -> str:
    """Cross-check the note against the proposed routes before accepting any lengths."""
    points = _points(source)
    markers = [_point(p) for p in points]
    routes = [(_point(s["start"]), _point(s["end"])) for s in segments]
    if "M/L" in markers or any("M/L" in pair for pair in routes):
        return "M/L 未定义高度，不能自动计算。"
    for marker in ("F/A", "F/B", "T/A", "T/B"):
        if marker in markers and not any(marker in pair for pair in routes):
            return f"分段未保留原文的 {marker} 端点。"
    if metrics:
        for endpoint in points + [s[key] for s in segments for key in ("start", "end")]:
            floor = endpoint.get("floor", "")
            if floor and metrics.row_for_floor(floor) is None:
                return f"锚点 {floor} 不在所选范围内。"
        for p in points:
            if p["floor"] and _point(p) in {"H/L", "L/L"} and not any(
                _point(s[k]) == _point(p) and normalize_floor_name(s[k].get("floor", "")) ==
                normalize_floor_name(p["floor"]) for s in segments for k in ("start", "end")
            ):
                return "分段未保留原文的楼层锚点。"
    if re.search(r"\b(?:ENLARGE|REDUCE)\b", source, re.I):
        diameters = [positive_decimal(d) for d in DIAMETER_RE.findall(source)]
        reported = [positive_decimal(s.get("diameter", "")) for s in segments]
        if len(diameters) < 2 or reported != diameters:
            return "变径管的管径数量或顺序不符，请核对是否漏段。"
        if len(routes) == 2 and len(markers) == 2 and (
            set(routes[0]) != {markers[0], "H/L"} or set(routes[1]) != {"H/L", markers[1]}
        ):
            return "变径管的分段端点与原文不符。"
    if "U/G" in markers:
        above = [set(pair) for s, pair in zip(segments, routes) if s.get("zone") == "above"]
        below = [set(pair) for s, pair in zip(segments, routes) if s.get("zone") == "below"]
        if not below:
            return "原文有 U/G，缺少地下段。"
        if "H/L" in markers or "F/A" in markers or "T/A" in markers:
            if {"L/L", "U/G"} not in below or not any(
                {"L/L", m} in above for m in markers if m in {"H/L", "F/A", "T/A"}
            ):
                return "通往 U/G 的地上、地下分段不完整，请核对 L/L 分界。"
    if "H/L" in markers and "U/G" not in markers and not any("H/L" in pair for pair in routes):
        return "分段遗漏 H/L 端点。"
    if "L/L" in markers and not any("L/L" in pair for pair in routes):
        return "分段遗漏 L/L 端点。"
    if re.search(r"\bUP\s+AS\s+V\.?\s*P\b", source, re.I) and (
        len(segments) < 2 or not any(_system(s, source) == "VP(R)" for s in segments)
    ):
        return "原文包含 UP AS VP，未识别到独立通气管段。"
    return ""


def _single_is_explicit(source: str, marker: str) -> bool:
    # Remove a floor range only. A dangling connector or illegible second
    # endpoint must never be treated as a deliberate single-end note.
    note = re.sub(r"[(（]\s*\d+\s*/?F\s*[-–~]\s*\d+\s*/?F\s*[)）]", "", source, flags=re.I)
    if [_point(p) for p in _points(note)] != [marker]:
        return False
    if re.search(r"(?i)\b(?:TO|ENLARGE|REDUCE|CHANGE|UP\s+AS)\b|[?？&…]", note):
        return False
    return re.sub(r"\s+", "", note).upper().rstrip(".,;，。；").endswith(marker)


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
            warnings.append("待确认：没有可核算的管段，模型原始结果未经校验。")
            groups.append(replace(group, warnings=warnings, confidence="low", review_required=True))
            continue
        source = group.source_text.strip()
        issue = _validate_routes(source, segments, metrics)
        missing_source = not source and bool(result.raw_text)
        if missing_source:
            warnings.append("待确认：缺少对应原文，无法核对分段。")
        if issue:
            warnings.append("待确认：" + issue)
        review = bool(issue or warnings or group.confidence == "low")
        for segment in segments:
            system = _system(segment, source)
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
                if issue:
                    raise ValueError(issue)
                a, b = _point(segment["start"]), _point(segment["end"])
                if (a or b) in {"F/A", "T/A"} and not (a and b):
                    if missing_source or group.warnings or len(segments) != 1 or (source and not _single_is_explicit(source, a or b)):
                        raise ValueError("无法确认是否只有单端，未套用默认长度")
                value, formula = _length(segment, height, metrics)
                length = format_length(value)
                start, end = segment["start"], segment["end"]
                route = " → ".join(
                    f"{p.get('floor', '')} {_point(p) or '(未标注)'}".strip() for p in (start, end)
                )
                calculations.append(f"{title}：{route}\n{formula}")
            except ValueError as exc:
                unresolved = True
                if not issue or str(exc) != issue:
                    warnings.append(f"待确认：{title}，{exc}。")
                length = "PENDING"
                calculations.append(f"{title}：待确认，{exc}")
            if positive_decimal(diameter) is None or not re.fullmatch(r"[A-Z][A-Z0-9-]*\(R\)", system):
                continue
            reported = _normalize_material(str(segment.get("material", "")))
            explicit = _source_material(source, zone)
            if explicit and reported and explicit != reported:
                warnings.append(f"待确认：{title} 原文材质 {explicit} 与识别值 {reported} 不同，计算采用 {explicit}。")
                review = True
            if segment.get("material") and not reported:
                warnings.append(f"待确认：{title} 材质无法识别，请检查原文。")
                review = True
            material = explicit or reported
            if not material:
                material = rules.small if positive_decimal(diameter) <= rules.smallLimit else getattr(rules, zone)
            calculations.append(f"{title}：{'明确材质' if explicit or reported else '默认材质'} {material}（输出覆盖前）")
            target = below if zone == "below" else above
            code = f"{system}{'-UG' if zone == 'below' else ''}/{material}/{diameter}/{length}/"
            target.append(code)
        if metrics and metrics.used_total_override:
            calculations.insert(0, f"范围总高采用手动值：{format_length(metrics.scope_total_a_to_b)}")
        groups.append(replace(
            group, above_results=above, below_results=below,
            above_result="\n".join(above), below_result="\n".join(below),
            warnings=list(dict.fromkeys(warnings)), calculations=calculations,
            confidence="low" if unresolved or review else group.confidence,
            review_required=unresolved or review,
        ))
    return AnalysisResult(groups=groups, raw_text=result.raw_text)
