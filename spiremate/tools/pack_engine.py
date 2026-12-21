"""Verify standalone, data-only actor files before packaging."""
from __future__ import annotations

import hashlib
import json
from pathlib import Path
import re

ROOT = Path(__file__).resolve().parents[1]
ENGINE = ROOT / "engine"
NEURAL = ROOT / ".work/neural"
ROLES = {"IRONCLAD", "SILENT", "DEFECT", "REGENT", "NECROBINDER", "FOOL", "UNIVERSAL"}


def digest(path: Path) -> str:
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def sources() -> dict[str, tuple[str, str]]:
    files = {}
    for line in (ENGINE / "models.sha256").read_text("ascii").splitlines():
        expected, name = line.split()
        role = name.partition("-")[0]
        if (not re.fullmatch("[a-f0-9]{64}", expected) or role in files or
                not re.fullmatch(r"[A-Za-z0-9_-]+\.pt", name)):
            raise ValueError(f"Invalid model entry: {name}")
        files[role] = (name, expected)
    if set(files) != ROLES:
        raise ValueError(f"Expected exactly these models: {sorted(ROLES)}")
    return files


def checked_models():
    for role, (_, raw_sha) in sources().items():
        cs = (NEURAL / f"Net_{role}.g.cs").read_text("utf-8")
        expected = re.search('const string Sha256 = "([a-f0-9]{64})"', cs)
        data = NEURAL / f"{role}.safetensors"
        if not expected or digest(data) != expected.group(1):
            raise ValueError(f"Weight digest mismatch for {role}. Run prepare_engine.py and rebuild.")
        with data.open("rb") as f:
            n = int.from_bytes(f.read(8), "little")
            if not 8 <= n <= 1024 * 1024:
                raise ValueError("Invalid tensor header")
            header = json.loads(f.read(n))
            meta = header.pop("__metadata__")
            if (meta["role"] != role or meta["source_sha256"] != raw_sha or
                    meta["format"] != "SpireMate.1" or not header or
                    any(t["dtype"] != "F32" for t in header.values())):
                raise ValueError(f"Bad metadata for {role}")
        yield data, expected.group(1)


if __name__ == "__main__":
    for path, sha in checked_models():
        print(f"{sha}  {path.name}")
