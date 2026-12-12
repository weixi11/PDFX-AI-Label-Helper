"""Release discovery and staged extraction. Never modify a live installation."""
import hashlib
import re
from pathlib import Path, PurePosixPath
import tempfile
import zipfile

import httpx

REPO = "weixi11/PDFX-AI-Label-Helper"
API = f"https://api.github.com/repos/{REPO}/releases/latest"


def version(tag):
    match = re.fullmatch(r"v(\d+)\.(\d+)\.(\d+)", tag)
    if not match:
        raise ValueError("仅支持稳定版 vX.Y.Z")
    return tuple(map(int, match.groups()))


def extract(archive, folder, digest):
    if not re.fullmatch("[0-9a-f]{64}", digest) or hashlib.sha256(archive.read_bytes()).hexdigest() != digest:
        raise ValueError("安装包 SHA-256 校验失败，现有版本未更改。")
    with zipfile.ZipFile(archive) as z:
        names = set()
        if sum(i.file_size for i in z.infolist()) > 512 * 1024 * 1024:
            raise ValueError("安装包过大。")
        for item in z.infolist():
            path = PurePosixPath(item.filename)
            if (not path.parts or path.is_absolute() or "\\" in item.filename or ":" in item.filename
                    or any(p.rstrip(" .") != p for p in path.parts)
                    or (str(path) not in {"AIAnnotation.pvp", "AIAnnotation.Core.dll", "manifest.sha256",
                                         "Install.ps1", "Install.cmd", "README.md"}
                        and path.parts[0] != "AIAnnotation")
                    or str(path).lower() in names or (item.external_attr >> 16) & 0o170000 == 0o120000):
                raise ValueError("安装包包含不允许的文件。")
            names.add(str(path).lower())
        if not {"aiannotation.pvp", "aiannotation.core.dll", "aiannotation/engine/worker.exe", "manifest.sha256",
                "aiannotation/interop/aiannotation.interop.dll"} <= names:
            raise ValueError("安装包不完整。")
        z.extractall(folder)


def release(current, requested, progress):
    with httpx.Client(follow_redirects=True, timeout=40, headers={"User-Agent": "AIAnnotation"}) as client:
        response = client.get(API)
        if response.status_code == 404:
            raise ValueError("尚未发布正式版本。")
        item = response.raise_for_status().json()
        tag = item["tag_name"]
        newer = version(tag) > version(current)
        name = f"AIAnnotation-{tag}-x64.zip"
        size = next(a["size"] for a in item["assets"] if a["name"] == name)
        if not requested:
            return dict(tag=tag, newer=newer, size=size, notes=item.get("body") or "")
        if requested != tag or not newer or size > 160*1024*1024:
            raise ValueError("版本已变化或包大小异常，请重新检查。")
        url = f"https://github.com/{REPO}/releases/download/{tag}/{name}"
        sha = client.get(url+".sha256").raise_for_status().text.split()[0].lower()
        stage = Path(tempfile.mkdtemp(prefix="AIAnnotation-"))
        try:
            archive = stage / name
            with client.stream("GET", url) as stream, archive.open("wb") as dest:
                stream.raise_for_status()
                for block in stream.iter_bytes(262144):
                    if dest.tell()+len(block)>size:
                        raise ValueError("安装包长度异常。")
                    dest.write(block)
                    progress(f"下载更新 {100*dest.tell()//size}%")
                if dest.tell()!=size:
                    raise ValueError("更新下载不完整。")
            extract(archive, stage/"payload", sha)
            return dict(stage=str(stage))
        except Exception:
            import shutil
            shutil.rmtree(stage, ignore_errors=True)
            raise
