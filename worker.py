"""One UTF-8 JSON request per private pipe. No listening socket or screenshot files."""
import base64
from dataclasses import asdict, fields
from io import BytesIO
import json
import os
from pathlib import Path
import sys

from PIL import Image
from engine import diagnostics, llm_client, profile, updates
from engine.calculator import positive_decimal, calculate_analysis
from engine.elevation_table import parse_elevation_table, format_length
from engine.models import AppSettings
from engine.providers import load_opencode_go_key


def dispatch(req, progress):
    cmd = req["action"]
    if cmd == "update":
        return updates.release(req["version"], req.get("tag"), progress)
    if cmd == "key":
        return {"key": load_opencode_go_key()}
    data = req["settings"]
    opt = AppSettings(**{f.name: data[f.name] for f in fields(AppSettings) if f.name in data})
    if cmd == "models":
        models = llm_client.list_models(opt)
        return dict(models=[m.id for m in models if m.suitable_for_screenshots])
    table_text = opt.elevation_table_text if opt.elevation_table_enabled else ""
    table = parse_elevation_table(table_text)
    if cmd == "floors":
        return dict(floors=table.floor_keys())
    start = opt.scope_start_floor if table_text else ""
    end = opt.scope_end_floor if table_text else ""
    total = req.get("total", "") if table_text else ""
    h = req.get("height","")
    if (h and positive_decimal(h) is None) or (total and positive_decimal(total) is None):
        raise ValueError("层高和手动总高必须是正数。")
    scope = table.build_scope_metrics(start,end,total) if table_text else None
    if opt.elevation_table_enabled and (not scope or scope.rows[0].floor_key != end
            or len(set(table.floor_keys())) != len(table.rows)
            or any(positive_decimal(r.height) is None for r in scope.rows)):
        raise ValueError("请核对楼层表，按从高到低排列，范围从低层选到高层。")
    if cmd == "scope":
        return dict(summary=format_length(scope.scope_total_a_to_b) if scope else "")
    if cmd != "analyze":
        raise ValueError("未知任务")
    root = Path(os.environ["AIANNOTATION_DATA_DIR"])
    profile.load(root/"rules/calculation.json")
    prompt = root/"rules/recognition.txt"
    if prompt.is_file():
        llm_client.SYSTEM_PROMPT = prompt.read_text(encoding="utf-8-sig")
    rule = (root/opt.rule_file).read_text(encoding="utf-8-sig")
    if not rule.strip():
        raise ValueError("规则文件为空。")
    progress("正在加载选区")
    with Image.open(BytesIO(base64.b64decode(req["image"], validate=True))) as image:
        raw = llm_client.LLMClient(opt, progress=progress).analyze(
            image, rule, h, table_text, False, start, end, total)
    progress("正在计算长度和材质")
    result = calculate_analysis(raw,h,table_text,start,end,total)
    return {"groups":[asdict(g) for g in result.groups]}


def send(**fields):
    print(json.dumps(fields, ensure_ascii=False, separators=(",",":")),flush=True)


if __name__=="__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    try:
        request = json.loads(sys.stdin.buffer.readline())
        diagnostics.register_secret(request.get("settings",{}).get("api_key",""))
        result = dispatch(request,lambda s:send(progress=s))
        send(**result)
    except Exception as exc:
        diagnostics.failure("worker_failed",exc)
        message = str(exc) if isinstance(exc,(OSError,ValueError,llm_client.LLMError)) else "任务失败，请检查网络、代理和日志。"
        send(error=diagnostics._clean(message)[:700])
