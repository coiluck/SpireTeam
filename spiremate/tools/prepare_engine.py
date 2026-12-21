"""Developer step. Verify the upstream models and generate the managed actors."""
from __future__ import annotations

import argparse
import shutil
import subprocess
import sys
import urllib.request
from pathlib import Path
from tempfile import TemporaryDirectory

from pack_engine import ENGINE, ROOT, digest, sources

URL = "https://github.com/YuuLuo/spirenet/releases/download/v2.1/"
UNIVERSAL_URL = ("https://raw.githubusercontent.com/plebrother/spirenet-universal/"
                 "e32322687cc969b0a8e936cfa22da56ff1fc947a/weights/")


def prepare(folder: Path, offline: bool):
    for role, (name, expected) in sources().items():
        destination = folder / name
        if not destination.exists():
            if offline:
                raise FileNotFoundError(destination)
            folder.mkdir(parents=True, exist_ok=True)
            url = (UNIVERSAL_URL if role == "UNIVERSAL" else URL) + name
            print(f"Downloading {role} from {url}", flush=True)
            with TemporaryDirectory(dir=folder) as tmp:
                part = Path(tmp) / name
                request = urllib.request.Request(url, headers={"User-Agent": "SpireMate-build"})
                with urllib.request.urlopen(request, timeout=180) as src, part.open("wb") as out:
                    shutil.copyfileobj(src, out)
                if digest(part) != expected:
                    raise RuntimeError(f"Download did not match engine/models.sha256 for {role}")
                part.rename(destination)
        if digest(destination) != expected:
            raise RuntimeError(f"Checksum mismatch. Left the original file untouched: {destination}")


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--models", type=Path, default=ENGINE / "models")
    p.add_argument("--offline", action="store_true", help="Do not download missing files.")
    args = p.parse_args()
    prepare(args.models, args.offline)
    subprocess.run([sys.executable, str(ROOT / "tools/managed/export.py"),
                    "--models", str(args.models.resolve())], check=True)
