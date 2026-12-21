#!/usr/bin/env bash
set -euo pipefail
root=$(cd "$(dirname "$0")/.." && pwd)
cd "${SPIRE_WORK:-$HOME/spireteam}"
export DOTNET_ROOT="$root/sdk" XDG_RUNTIME_DIR="$PWD/runtime" OMP_NUM_THREADS=1
export PATH="$DOTNET_ROOT:$PWD/venv/bin:$PATH"
mkdir -p phase3
case "${1:-}" in
build)
  if patch -p1 --forward --dry-run < "$root/scripts/host-blitz.patch" >/dev/null; then
    patch -p1 < "$root/scripts/host-blitz.patch"
  else
    patch -p1 -R --dry-run < "$root/scripts/host-blitz.patch" >/dev/null
  fi
  dotnet build host/SpireHost/SpireHost.csproj -c Release --no-restore
  sed 's/"--serve"/"--serve", "--blitz"/' py/configs/hosts/linux_lowmem.toml > phase3/blitz.toml
  ;;
eval)
  cp "$root/scripts/phase3.json" eval/panels/phase3-blitz.json
  cd py
  # Upstream deletes stderr after evaluation, including the shop and treasure counters.
  sed '/shutil.rmtree(a.out \/ "host-logs")/d' spire/habit_eval.py > spire/phase3diag.py
  mkdir ../phase3/final
  pids=()
  for shop in model priority; do
    SPIRE_BLITZ_SHOP=$shop python -B -m spire.phase3diag --checkpoint ../universal115.pt \
      --panel ../eval/panels/phase3-blitz.json --host-config ../phase3/blitz.toml \
      --habit baseline --commit-select on --removal-rule configs/removal-ratings.json \
      --rules-mode free --envs 16 --gamelog-games 0 --out "../phase3/final/$shop" \
      >"../phase3/final/$shop.log" 2>&1 &
    pids+=("$!")
  done
  status=0
  for pid in "${pids[@]}"; do wait "$pid" || status=1; done
  exit "$status"
  ;;
*) echo 'Expected build or eval' >&2; exit 2 ;;
esac
