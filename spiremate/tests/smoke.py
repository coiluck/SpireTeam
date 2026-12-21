"""Check release contents, hashes and equivalence to the Workshop upload."""
from __future__ import annotations

import hashlib
import json
from pathlib import Path
import sys
import zipfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))
from pack_engine import ROLES, digest, checked_models
from Package import notice


def check(dist: Path):
    manifest = ROOT / "SpireMate.json"
    version = json.loads(manifest.read_text("utf-8"))["version"]
    filename = f"SpireMate-{version}-win64.zip"
    content = dist / f"Steam-{version}/content"
    expected = {f"models/{r}.safetensors" for r in ROLES} | {"SpireMate.dll", "SpireMateBeta.dll", "SpireMate.json", "NOTICE.txt"}
    hashes = {"models/" + path.name: sha for path, sha in checked_models()}
    hashes.update({"SpireMate.dll": digest(ROOT / "bin/Release/net9.0/SpireMate.dll"),
                   "SpireMateBeta.dll": digest(ROOT / "bin/Beta/net9.0/SpireMateBeta.dll"),
                   "SpireMate.json": digest(manifest),
                   "NOTICE.txt": hashlib.sha256(notice().encode()).hexdigest()})
    checksum = dist / (filename + ".sha256")
    if not checksum.exists():
        checksum = dist / "SHA256SUMS.txt"
    if checksum.read_text("ascii").split() != [digest(dist / filename), filename]:
        raise ValueError("Archive digest mismatch")
    if {p.relative_to(content).as_posix() for p in content.rglob("*") if p.is_file()} != expected:
        raise ValueError("Unexpected Workshop content")
    with zipfile.ZipFile(dist / filename) as z:
        if sorted(z.namelist()) != sorted("SpireMate/" + name for name in expected):
            raise ValueError("Unexpected release content")
        for name in sorted(expected):
            with z.open("SpireMate/" + name) as src:
                sha = hashlib.file_digest(src, "sha256").hexdigest()
            if not sha == digest(content / name) == hashes[name]:
                raise ValueError("Unexpected file " + name)
            print("OK", name)
    print(f"Verified {len(ROLES)} models, embedded license notices and identical Workshop / manual files.")


if __name__ == "__main__":
    check(Path(sys.argv[1]) if len(sys.argv) == 2 else ROOT / "dist")
