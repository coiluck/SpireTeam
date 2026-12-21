#!/usr/bin/env bash
# Run after Phase 3. Use its original model host and a separate build for the MOD's shop.
set -euo pipefail
root=$(cd "$(dirname "$0")/.." && pwd)
cd "${SPIRE_WORK:-$HOME/spireteam}"
export DOTNET_ROOT="$root/sdk" XDG_RUNTIME_DIR="$PWD/runtime" OMP_NUM_THREADS=1
export PATH="$DOTNET_ROOT:$PWD/venv/bin:$PATH"
run=$(mktemp -d "$PWD/blitz-shop.XXXXXX")
echo "$run"
cp -a host "$run/host"
patch -d "$run" -p1 < "$root/scripts/blitz-shop.patch"
{ echo "#define STS2_BETA"; cat "$root/spiremate/src/BlitzShop.cs"; } > "$run/host/SpireHost.Driver.Rooms/BlitzShop.cs"
dotnet build "$run/host/SpireHost/SpireHost.csproj" -c Release
sed "s|{repo}/host/out/|{repo}/${run##*/}/host/out/|g" phase3/blitz.toml > "$run/adaptive.toml"
cd py
config=../phase3/blitz.toml
for shop in model adaptive; do
  SPIRE_BLITZ_SHOP=$shop python -B -m spire.phase3diag --checkpoint ../universal115.pt \
    --panel "$root/scripts/blitz-shop.json" --host-config "$config" \
    --habit baseline --commit-select on --removal-rule configs/removal-ratings.json \
    --rules-mode free --envs 16 --gamelog-games 0 --out "$run/$shop" > "$run/$shop.log" 2>&1
  config="$run/adaptive.toml"
done
python "$root/scripts/blitz-shop-report.py" "$run" "$run/report"
