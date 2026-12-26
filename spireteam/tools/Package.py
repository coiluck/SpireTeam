"""Build the release zip and a matching flat Steam Workshop content folder."""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import re
import shutil
from tempfile import TemporaryDirectory
import zipfile

from pack_engine import ROOT, checked_models, digest

LICENSES = ("NOTICE.md", "LICENSE", "vendor/LICENSE-SpireAdvisor.txt", "vendor/LICENSE-SpireNet.txt",
            "vendor/LICENSE-SpireNet-Universal.txt")


def notice() -> str:
    return "\n\n".join((ROOT / p).read_text("utf-8").strip() for p in LICENSES) + "\n"


def collect(folder: Path) -> str:
    manifest = ROOT / "SpireTeam.json"
    description = json.loads(manifest.read_text("utf-8"))
    version = description["version"]
    if (not re.fullmatch(r"\d+\.\d+\.\d+", version)
            or description["id"] != "SpireTeam" or description["dependencies"]
            or f"<Version>{version}</Version>" not in (ROOT / "SpireTeam.csproj").read_text("utf-8")):
        raise ValueError("Check manifest and assembly versions")
    if description["min_game_version"] != "0.115.0":
        raise ValueError("Expected a v0.115.0 manifest")
    folder.mkdir(parents=True)
    artifact = ROOT / "bin/Release/net9.0/SpireTeam.dll"
    binary = artifact.read_bytes()
    if (b"SpireTeamHarness" in binary or b"SpireTeam.vocab.json" not in binary
            or "v0.115.0".encode("utf-16-le") not in binary or b"SpireTeam.dll" not in binary
            or version.encode() not in binary):
        raise ValueError("Invalid game assembly: SpireTeam.dll")
    shutil.copyfile(artifact, folder / "SpireTeam.dll")
    shutil.copyfile(manifest, folder / "SpireTeam.json")
    (folder / "NOTICE.txt").write_text(notice(), "utf-8", newline="\n")
    models = folder / "models"
    models.mkdir()
    shutil.copyfile(ROOT / ".work/forecast/forecast.zip", models / "forecast.zip")
    for path, fingerprint in checked_models():
        if fingerprint.encode("utf-16-le") not in binary:
            raise ValueError(f"{path.name} differs from the compiled model. Rebuild the mod.")
        shutil.copyfile(path, models / path.name)
    return version


def archive(folder: Path, target: Path):
    with zipfile.ZipFile(target, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=6) as package:
        for path in sorted(folder.rglob("*")):
            if not path.is_file():
                continue
            info = zipfile.ZipInfo(path.relative_to(folder.parent).as_posix(), (2026, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            info.create_system = 3
            info.external_attr = 0o100644 << 16
            with path.open("rb") as inp, package.open(info, "w") as out:
                shutil.copyfileobj(inp, out, 1024 * 1024)


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--output", type=Path, default=ROOT / "dist")
    args = p.parse_args()
    dest = args.output.resolve()
    dest.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory(dir=dest) as temp:
        work = Path(temp)
        folder = work / "SpireTeam"
        version = collect(folder)
        filename = f"SpireTeam-{version}-win64.zip"
        archive(folder, work / filename)
        sha = digest(work / filename)
        (work / "SHA256SUMS.txt").write_text(f"{sha}  {filename}\n", "ascii", newline="\n")
        shutil.copyfile(work / "SHA256SUMS.txt", work / (filename + ".sha256"))
        # Keep Steam's app workspace (with the publisher ID) outside the release output.
        content = dest / f"Steam-{version}/content"
        if content.exists():
            expected = {x.relative_to(folder) for x in folder.rglob("*")}
            actual = {x.relative_to(content) for x in content.rglob("*")}
            if actual | {Path("models/forecast.zip")} != expected or any(x.is_symlink() or x.is_junction() for x in [content.parent, content, *content.rglob("*")]):
                raise ValueError(f"Unexpected files or links in {content}. Build into a fresh directory.")
        shutil.copytree(folder, content, dirs_exist_ok=True)
        gpu = "SpireTeam-GPU.tar.gz"
        shutil.copyfile(ROOT / ".work/forecast" / gpu, dest / gpu)
        (dest / (gpu + ".sha256")).write_text(f"{digest(dest / gpu)}  {gpu}\n", "ascii")
        for name in (filename, filename + ".sha256", "SHA256SUMS.txt"):
            (work / name).replace(dest / name)
        print(f"{sha}  {filename}\nSteam content: {content}")


if __name__ == "__main__":
    main()
