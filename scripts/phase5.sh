#!/usr/bin/env bash
# ゲーム v0.115.0 用の重みを生成し、SpireTeamのDLLをビルドする。
set -euo pipefail
root=$(cd "$(dirname "$0")/.." && pwd)
game=${1:-"/mnt/d/AppFolder/steam/steamapps/common/Slay the Spire 2"}
cd "$root/spireteam"
export DOTNET_ROOT="$root/sdk" PATH="$root/sdk:$PATH" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
export CUDA_VISIBLE_DEVICES=
python="${SPIRE_WORK:-$HOME/spireteam}/venv/bin/python"
sha=395dc11003ea6abed934d9ce13cec62c151715b30399a0d7805978a4e3bdbbf0

# 元モデルの照合と変換後、重みのメタデータと生成コード内のSHA-256を検証する。
"$python" tools/prepare_engine.py --offline
"$python" tools/pack_engine.py

mkdir -p .work/refs
dotnet build tools/Publicizer/Publicizer.csproj -c Release
publicize=tools/Publicizer/bin/Release/net9.0/Publicizer.dll
dotnet "$publicize" "$game/data_sts2_windows_x86_64/sts2.dll" .work/refs/sts2.dll --expect-sha256 "$sha"
options=(-c Release "-p:GameDir=$game")
dotnet build SpireTeam.csproj "${options[@]}"
dotnet "$publicize" bin/Release/net9.0/SpireTeam.dll .work/refs/SpireTeam.dll
dotnet build tests/Driver/SpireTeamHarness.csproj "${options[@]}"
dotnet run --project tests/Voting/VoteChecks.csproj -c Release
