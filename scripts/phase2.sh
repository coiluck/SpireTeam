#!/usr/bin/env bash
set -euo pipefail
root=$(cd "$(dirname "$0")/.." && pwd)
cd "${SPIRE_WORK:-$HOME/spireteam}"
export DOTNET_ROOT="$root/sdk" XDG_RUNTIME_DIR="$PWD/runtime" OMP_NUM_THREADS=1
export PATH="$DOTNET_ROOT:$PWD/venv/bin:$PATH"
mkdir -p phase2
cd py
pids=()
for i in 0 1; do
  panel="phase2-$i.json"
  cp "$root/scripts/$panel" "../eval/panels/$panel"
  out="../phase2/$i"
  if [[ -f "$out/summary.json" ]]; then continue; fi
  python -B -m spire.habit_eval --checkpoint ../universal115.pt \
    --panel "../eval/panels/$panel" --host-config configs/hosts/linux_lowmem.toml \
    --habit baseline --commit-select on --removal-rule configs/removal-ratings.json \
    --rules-mode free --envs 16 --gamelog-games 0 --out "$out" >"../phase2/$i.log" 2>&1 &
  pids+=("$!")
done
status=0
for pid in "${pids[@]}"; do wait "$pid" || status=1; done
exit "$status"
