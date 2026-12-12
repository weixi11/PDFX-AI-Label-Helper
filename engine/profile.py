"""Per-installation numeric settings, loaded once per analysis process."""
from decimal import Decimal, InvalidOperation
import json
from pathlib import Path
import re
from types import SimpleNamespace

rules = SimpleNamespace()


def load(path: Path):
    data = json.loads(path.read_text(encoding="utf-8-sig"))
    try:
        suffix = data.get("vpRwpSystem", "")
        if not isinstance(suffix, str) or (suffix and not re.fullmatch(r"[A-Z][A-Z0-9-]{0,23}", suffix)):
            raise ValueError
        rules.vp_rwp_system = suffix
        for key in ("high", "low", "underground", "single", "smallLimit"):
            number = Decimal(str(data[key]))
            if not number.is_finite() or number <= 0:
                raise ValueError
            setattr(rules, key, number)
        for key in ("small", "above", "below"):
            material = data[key]
            if not isinstance(material, str) or not re.fullmatch("[A-Za-z0-9.-]{1,24}", material):
                raise ValueError
            setattr(rules, key, material)
    except (KeyError, InvalidOperation, TypeError, ValueError) as exc:
        raise ValueError("计算配置不完整或数值无效，请检查 calculation.json。") from exc
