#!/usr/bin/env bash
# One short pipeline test. Use a separate run, never overwrite the baseline.
set -euo pipefail
root=$(cd "$(dirname "$0")/.." && pwd)
cd "${SPIRE_WORK:-$HOME/spireteam}"
export DOTNET_ROOT="$root/sdk" XDG_RUNTIME_DIR="$PWD/runtime" OMP_NUM_THREADS=1
export PATH="$DOTNET_ROOT:$PWD/venv/bin:$PATH"
test ! -e runs/phase3-mix
cp "$root/scripts/phase3.json" eval/panels/phase3-blitz.json
cd py
python - <<'PY'
import json
from pathlib import Path
c = json.loads(Path('../tiny.json').read_text())
c.update(run_name="phase3-mix", max_updates=2, duration_s=360)
c["episodes"] = dict(lineups=[["IRONCLAD+SILENT", 1.0]], ascensions=[[5, 1.0]], seeds="rng")
c["rollout"].update(segment_len=128, max_pending_steps=256)
c["learner"].update(iteration_samples=1024)
Path('../phase3/mix.json').write_text(json.dumps(c, indent=2))
PY
export SPIRE_MIX_BLITZ=1 SPIRE_BLITZ_SHOP=priority
python -B -u -m spire.train --config ../phase3/mix.json --resume --resume-from ../init.pt >../phase3/mix.log 2>&1
grep '^mix_by_env' ../phase3/mix.log
