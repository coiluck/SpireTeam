#!/usr/bin/env bash
# SpireMateのv0.115.0用DLLだけをビルドする。重みと起動用DLLは公式v0.6.0のものを使う。
set -euo pipefail
root=$(cd "$(dirname "$0")/.." && pwd)
game=${1:-"/mnt/d/AppFolder/steam/steamapps/common/Slay the Spire 2"}
cd "$root/spiremate"
export DOTNET_ROOT="$root/sdk" PATH="$root/sdk:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
export CUDA_VISIBLE_DEVICES=
official=.work/official/x/SpireMate
sha=395dc11003ea6abed934d9ce13cec62c151715b30399a0d7805978a4e3bdbbf0

"${SPIRE_WORK:-$HOME/spireteam}/venv/bin/python" tools/prepare_engine.py --offline
python3 - "$official/models" <<'PY'
import hashlib, re, shutil, sys
from pathlib import Path
# 変換結果と公式の重みは丸め誤差だけが違う。ヘッダーの一致を確認して公式側に揃える。
def header(p):
    with p.open("rb") as f:
        return f.read(int.from_bytes(f.read(8), "little"))
for code in Path(".work/neural").glob("Net_*.g.cs"):
    name = code.name[4:-5] + ".safetensors"
    ours, theirs = Path(".work/neural") / name, Path(sys.argv[1]) / name
    assert header(ours) == header(theirs), name
    shutil.copyfile(theirs, ours)
    text, n = re.subn('(const string Sha256 = ")[a-f0-9]{64}', r"\g<1>" + hashlib.sha256(theirs.read_bytes()).hexdigest(), code.read_text("utf-8"))
    assert n == 1, name
    code.write_text(text, "utf-8")
PY

mkdir -p .work/refs/beta bin/Release/net9.0
cp "$official/SpireMate.dll" bin/Release/net9.0/
dotnet build tools/Publicizer/Publicizer.csproj -c Release
publicize=tools/Publicizer/bin/Release/net9.0/Publicizer.dll
dotnet "$publicize" "$game/data_sts2_windows_x86_64/sts2.dll" .work/refs/beta/sts2.dll --expect-sha256 "$sha"
options=(-c Release "-p:GameDir=$game" -p:Beta=true)
dotnet build SpireMate.csproj "${options[@]}"
dotnet "$publicize" bin/Beta/net9.0/SpireMateBeta.dll .work/refs/beta/SpireMateBeta.dll
dotnet build tests/Driver/SpireMateHarness.csproj "${options[@]}"
dotnet run --project tests/Voting/VoteChecks.csproj -c Release
