"""Check release contents, hashes and equivalence to the Workshop upload."""
from __future__ import annotations

import hashlib
import json
from pathlib import Path
import sys
import tarfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
from pack_engine import ROLES, digest, checked_models
from Package import notice


def check(dist: Path):
    manifest = ROOT / "SpireTeam.json"
    version = json.loads(manifest.read_text("utf-8"))["version"]
    filename = f"SpireTeam-{version}-win64.zip"
    content = dist / f"Steam-{version}/content"
    expected = {f"models/{r}.safetensors" for r in ROLES} | {"SpireTeam.dll", "SpireTeam.json", "NOTICE.txt"}
    hashes = {"models/" + path.name: sha for path, sha in checked_models()}
    expected.add("models/forecast.zip")
    hashes["models/forecast.zip"] = digest(ROOT / ".work/forecast/forecast.zip")
    gpu = dist / "SpireTeam-GPU.tar.gz"
    gpu_hash = digest(gpu)
    if (gpu_hash != digest(ROOT / ".work/forecast" / gpu.name)
            or (dist / (gpu.name + ".sha256")).read_text("ascii").split() != [gpu_hash, gpu.name]):
        raise ValueError("GPU archive digest mismatch")
    vocab = (ROOT / "engine/vocab/vocab.json").read_bytes()
    with tarfile.open(gpu) as archive:
        linux = set(archive.getnames())
        if archive.extractfile("forecast/vocab/vocab.json").read() != vocab:
            raise ValueError("WSL vocabulary differs from the mod")
        if archive.extractfile("forecast/serve.py").read() != (ROOT / "forecast/serve.py").read_bytes():
            raise ValueError("Outdated WSL inference worker")
        with archive.extractfile("universal115.pt") as model:
            if hashlib.file_digest(model, "sha256").hexdigest() != digest(ROOT / ".work/forecast/universal115.pt"):
                raise ValueError("WSL checkpoint differs from the ONNX export input")
    with zipfile.ZipFile(content / "models/forecast.zip") as archive:
        windows = set(archive.namelist())
        if archive.read("actor.json") != vocab or archive.read("vocab/vocab.json") != vocab:
            raise ValueError("Windows vocabulary differs from the mod")
        with archive.open("actor.onnx") as model:
            if hashlib.file_digest(model, "sha256").hexdigest() != digest(ROOT / ".work/forecast/actor.onnx"):
                raise ValueError("Outdated Windows inference model")
    if not {"forecast/SpireHost.dll", "forecast/serve.py", "setup.sh", "universal115.pt", "runtime.tar.gz"} <= linux:
        raise ValueError("Incomplete WSL worker")
    if not {"dotnet.exe", "SpireHost.dll", "onnxruntime.dll", "actor.onnx", "actor.json", "assemblies.txt"} <= windows:
        raise ValueError("Incomplete Windows worker")
    for name in windows | linux:
        if Path(name).name in {"sts2.dll", "GodotSharp.dll", "catalog.json", "fair-localization-eng.json"}:
            raise ValueError("Unexpected game data " + name)
    hashes.update({"SpireTeam.dll": digest(ROOT / "bin/Release/net9.0/SpireTeam.dll"),
                   "SpireTeam.json": digest(manifest),
                   "NOTICE.txt": hashlib.sha256(notice().encode()).hexdigest()})
    checksum = dist / (filename + ".sha256")
    if not checksum.exists():
        checksum = dist / "SHA256SUMS.txt"
    if checksum.read_text("ascii").split() != [digest(dist / filename), filename]:
        raise ValueError("Archive digest mismatch")
    if {p.relative_to(content).as_posix() for p in content.rglob("*") if p.is_file()} != expected:
        raise ValueError("Unexpected Workshop content")
    with zipfile.ZipFile(dist / filename) as z:
        if sorted(z.namelist()) != sorted("SpireTeam/" + name for name in expected):
            raise ValueError("Unexpected release content")
        for name in sorted(expected):
            with z.open("SpireTeam/" + name) as src:
                sha = hashlib.file_digest(src, "sha256").hexdigest()
            if not sha == digest(content / name) == hashes[name]:
                raise ValueError("Unexpected file " + name)
            print("OK", name)
    print(f"Verified {len(ROLES)} models, embedded license notices and identical Workshop / manual files.")


if __name__ == "__main__":
    check(Path(sys.argv[1]) if len(sys.argv) == 2 else ROOT / "dist")
