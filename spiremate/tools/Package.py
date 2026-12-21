"""Build the universal zip and a matching flat Steam Workshop content folder."""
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
    manifest = ROOT / "SpireMate.json"
    description = json.loads(manifest.read_text("utf-8"))
    version = description["version"]
    if (not re.fullmatch(r"\d+\.\d+\.\d+", version)
            or description["id"] != "SpireMate" or description["dependencies"]
            or f"<Version>{version}</Version>" not in (ROOT / "SpireMate.csproj").read_text("utf-8")):
        raise ValueError("Check manifest and assembly versions")
    if description.get("extra_dlls") != ["SpireMateBeta.dll"] or description["min_game_version"] != "0.111.1":
        raise ValueError("Expected a dual-branch manifest")
    folder.mkdir(parents=True)
    binaries = []
    for config, name, game in (("Release", "SpireMate.dll", "v0.111.1"), ("Beta", "SpireMateBeta.dll", "v0.115.0")):
        artifact = ROOT / f"bin/{config}/net9.0/{name}"
        binary = artifact.read_bytes()
        if (b"SpireMateHarness" in binary or b"SpireMate.vocab.json" not in binary
                or game.encode("utf-16-le") not in binary or name.encode() not in binary
                or version.encode() not in binary):
            raise ValueError(f"Invalid game assembly: {name}")
        binaries.append(binary)
        shutil.copyfile(artifact, folder / name)
    shutil.copyfile(manifest, folder / "SpireMate.json")
    (folder / "NOTICE.txt").write_text(notice(), "utf-8", newline="\n")
    models = folder / "models"
    models.mkdir()
    for path, fingerprint in checked_models():
        if not all(fingerprint.encode("utf-16-le") in dll for dll in binaries):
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
        folder = work / "SpireMate"
        version = collect(folder)
        filename = f"SpireMate-{version}-win64.zip"
        archive(folder, work / filename)
        sha = digest(work / filename)
        (work / "SHA256SUMS.txt").write_text(f"{sha}  {filename}\n", "ascii", newline="\n")
        shutil.copyfile(work / "SHA256SUMS.txt", work / (filename + ".sha256"))
        # Keep Steam's app workspace (with the publisher ID) outside the release output.
        content = dest / f"Steam-{version}/content"
        if content.exists():
            expected = {x.relative_to(folder) for x in folder.rglob("*")}
            actual = {x.relative_to(content) for x in content.rglob("*")}
            if actual != expected or any(x.is_symlink() or x.is_junction() for x in [content.parent, content, *content.rglob("*")]):
                raise ValueError(f"Unexpected files or links in {content}. Build into a fresh directory.")
        shutil.copytree(folder, content, dirs_exist_ok=True)
        for name in (filename, filename + ".sha256", "SHA256SUMS.txt"):
            (work / name).replace(dest / name)
        print(f"{sha}  {filename}\nSteam content: {content}")


if __name__ == "__main__":
    main()
