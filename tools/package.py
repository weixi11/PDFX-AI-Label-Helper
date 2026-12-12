"""Build a release strictly from a clean production build and public inputs."""
from hashlib import sha256
from pathlib import Path
import zipfile

dist = Path("dist")
version = Path("version.txt").read_text(encoding="utf-8-sig").strip().lstrip("v")
output = Path("release")
output.mkdir(exist_ok=True)
archive = output / f"AIAnnotation-v{version}-x64.zip"
core = dist / "AIAnnotation.Core.dll"
if b"HostTest" in core.read_bytes() or b"A\x00I\x00A\x00_\x00T\x00E\x00S\x00T" in core.read_bytes():
    raise RuntimeError("Host instrumentation found")
files = [core, dist / "AIAnnotation.pvp", dist / "AIAnnotation/Install.ps1",
         dist / "AIAnnotation/Interop/AIAnnotation.Interop.dll",
         dist / "AIAnnotation/rules/example.md", dist / "AIAnnotation/rules/example.json"]
for part in ("Engine", "Notices"):
    files.extend(sorted(p for p in (dist/"AIAnnotation"/part).rglob("*") if p.is_file()))
if dist / "AIAnnotation/Engine/worker.exe" not in files:
    raise RuntimeError("Missing worker")
manifest = []
with zipfile.ZipFile(archive, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=7) as z:
    for path in files:
        name = path.relative_to(dist).as_posix()
        if path.is_symlink() or path.name.lower() in {"settings.json", "recognition.txt", "calculation.json", ".env"} or path.suffix.lower() in {".pdf", ".log", ".key", ".pfx"}:
            raise RuntimeError(name)
        manifest.append(f"{sha256(path.read_bytes()).hexdigest()}  {name}\n")
        z.write(path, name)
    z.writestr("manifest.sha256", "".join(manifest))
    z.write("tools/Install.ps1", "Install.ps1")
    z.writestr("Install.cmd", '@echo off\r\npowershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install.ps1"\r\npause\r\n')
    z.write("README.md")
digest = sha256(archive.read_bytes()).hexdigest()
archive.with_suffix(".zip.sha256").write_text(f"{digest}  {archive.name}\n", encoding="ascii")
print(archive, archive.stat().st_size, digest)
