"""Build both redistributable forecast workers under WSL, after exporting the actor."""

from pathlib import Path
import hashlib
import runpy
import subprocess
import sys
import tarfile
import urllib.request
import zipfile

here = Path(__file__).resolve().parent
work = here.parent / ".work/forecast"
work.mkdir(parents=True, exist_ok=True)
ev = Path.home() / "spireteam"
runtime = (
    "https://builds.dotnet.microsoft.com/dotnet/Runtime/9.0.17/dotnet-runtime-9.0.17-"
)
nuget = "https://api.nuget.org/v3-flatcontainer/"


def fetch(name, url, sha):
    path = work / name
    if not path.exists():
        urllib.request.urlretrieve(url, path)
    if hashlib.sha256(path.read_bytes()).hexdigest() != sha:
        raise ValueError(f"Unexpected digest for {path}")
    return path


def package(name, version, file, sha):
    return zipfile.ZipFile(
        fetch(file, f"{nuget}{name}/{version}/{name}.{version}.nupkg", sha)
    )


def host_files(target):
    folder = work / target
    yield from folder.glob("SpireHost*.dll")
    yield folder / "SpireHost.deps.json"
    yield folder / "SpireHost.runtimeconfig.json"
    vocab = folder / "vocab/vocab.json"
    if vocab.read_bytes() != (here.parent / "engine/vocab/vocab.json").read_bytes():
        raise ValueError(f"{target} host vocabulary differs from the actor")
    yield vocab


win = fetch(
    "runtime.zip",
    runtime + "win-x64.zip",
    "d553d8064ad504a7c1c2fe57c360eab6f895fbaafa03e954a5a95bd7525c4c5f",
)
linux = fetch(
    "linux.tar.gz",
    runtime + "linux-x64.tar.gz",
    "821692cc0b6a8e8e220b057ea73dfec779319ced64d1b5c53a1d879e767b5193",
)
managed = package(
    "microsoft.ml.onnxruntime.managed",
    "1.29.0",
    "m.zip",
    "81484c028e827d90028f4a4229c4a5bdc444952d02da8463d819139b13aa7e27",
)
native = package(
    "microsoft.ml.onnxruntime",
    "1.29.0",
    "n.zip",
    "4557021fec4da3924e2e12ff44b1cc50b176de0d2c5c7daa89ab11c208b3a454",
)
tensors = package(
    "system.numerics.tensors",
    "9.0.0",
    "t.zip",
    "b750243c36002a62b28b1ac5d3fbc284ad340ba1494cc36aca110611a0b1f959",
)
(work / "Microsoft.ML.OnnxRuntime.dll").write_bytes(
    managed.read("lib/net8.0/Microsoft.ML.OnnxRuntime.dll")
)
(work / "System.Numerics.Tensors.dll").write_bytes(
    tensors.read("lib/net9.0/System.Numerics.Tensors.dll")
)
for target in ("win", "linux"):
    subprocess.run([sys.executable, here / "build.py", target], check=True)

prepare = ev / "host/tools/prepare_game_dir.py"
with zipfile.ZipFile(work / "forecast.zip", "w", zipfile.ZIP_STORED) as z:
    with zipfile.ZipFile(win) as rt:
        for name in rt.namelist():
            z.writestr(name, rt.read(name))
    for path in host_files("win"):
        z.write(path, path.relative_to(work / "win"))
    for name in ("Microsoft.ML.OnnxRuntime.dll", "System.Numerics.Tensors.dll"):
        z.write(work / name, name)
    z.writestr(
        "onnxruntime.dll", native.read("runtimes/win-x64/native/onnxruntime.dll")
    )
    for source, prefix, names in [
        (native, "ORT-", ["LICENSE", "ThirdPartyNotices.txt"]),
        (tensors, "Tensors-", ["LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"]),
    ]:
        for name in names:
            z.writestr(prefix + name, source.read(name))
    z.writestr("assemblies.txt", "\n".join(runpy.run_path(str(prepare))["ASSEMBLIES"]))
    z.write(here.parent / "engine/vocab/vocab.json", "actor.json")
    z.write(work / "actor.onnx", "actor.onnx")

with tarfile.open(work / "SpireTeam-GPU.tar.gz", "w:gz") as out:
    out.add(linux, "runtime.tar.gz")
    out.add(prepare, "prepare_game_dir.py")
    out.add(here / "setup.sh", "setup.sh")
    out.add(here / "serve.py", "forecast/serve.py")
    for path in host_files("linux"):
        out.add(path, "forecast/" + path.relative_to(work / "linux").as_posix())
    for path in (ev / "py/spire").rglob("*.py"):
        out.add(path, path.relative_to(ev))
    out.add(work / "universal115.pt", "universal115.pt")
    out.add(here.parent / "engine/vocab/removal-ratings.json", "py/configs/removal-ratings.json")
    for path in (here.parent / "vendor").glob("LICENSE*.txt"):
        out.add(path, path.name)
