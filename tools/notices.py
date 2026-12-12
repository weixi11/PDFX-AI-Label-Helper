from pathlib import Path
import importlib.metadata as meta
import sys
out = Path("dist/AIAnnotation/Notices")
out.mkdir(exist_ok=True)
for name in ("httpx","httpcore","socksio","certifi","anyio","idna","pillow","h11","typing_extensions","pyinstaller"):
    dist=meta.distribution(name)
    docs=[p for p in dist.files if "license" in p.name.lower() or p.name.lower().startswith("copying")]
    if docs:
        (out/(name+".txt")).write_text("\n".join(p.read_text(encoding="utf8") for p in docs),encoding="utf8")
(out/"Python.txt").write_bytes((Path(sys.base_prefix)/"LICENSE.txt").read_bytes())
