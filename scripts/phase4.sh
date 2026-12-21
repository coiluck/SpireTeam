#!/usr/bin/env bash
set -euo pipefail
root=$(cd "$(dirname "$0")/.." && pwd)
cd "${SPIRE_WORK:-$HOME/spireteam}"
export DOTNET_ROOT="$root/sdk" XDG_RUNTIME_DIR="$PWD/runtime" OMP_NUM_THREADS=1
export PATH="$DOTNET_ROOT:$PWD/venv/bin:$PATH"
mkdir -p phase4
cp "$root/scripts/phase4.json" eval/panels/phase4.json
case "$1" in
build)
  if patch -p1 -N --dry-run < "$root/scripts/host-custom.patch" >/dev/null; then
    patch -p1 < "$root/scripts/host-custom.patch"
  else
    patch -p1 -R --dry-run < "$root/scripts/host-custom.patch" >/dev/null
  fi
  dotnet build host/SpireHost/SpireHost.csproj -c Release --no-restore
  cd py
  PYTHONPATH=. python -B "$root/scripts/check_custom.py"
  ;;
prepare)
  cd py
  python - <<'PY'
import json, torch
from pathlib import Path
p = Path('../phase4')
c = json.loads(Path('../tiny.json').read_text())
c.update(run_name="phase4-mix", max_updates=3, duration_s=600)
c["episodes"] = dict(lineups=[["IRONCLAD+SILENT", 1.0]], ascensions=[[5, 1.0]], seeds="rng")
c["model"]["custom_rules"] = True
c["hosts"]["envs_per_actor"] = 12
c["actor"]["max_batch"] = 12
c["rollout"].update(segment_len=128, max_pending_steps=256)
c["learner"].update(iteration_samples=1536)
(p/'mix.json').write_text(json.dumps(c, indent=2))
t = torch.load('../universal115.pt', map_location='cpu', weights_only=False)
t['extra']['model_config']['custom_rules'] = True
t['ema']['custom_proj.weight'] = torch.zeros(t['ema']['cond_asc.weight'].shape[1], 22)
torch.save(t, p/'custom.pt')
PY
  PYTHONPATH=. python "$root/external/universal/training/scripts/convert_ckpt.py" --config ../phase4/mix.json --ckpt ../phase4/custom.pt --out ../phase4/init.pt
  PYTHONPATH=. python -B "$root/scripts/check_flags.py"
  ;;
train)
  test ! -e runs/phase4-mix
  cd py
  export SPIRE_MIX_BLITZ=1 SPIRE_BLITZ_SHOP=priority
  export SPIRE_CUSTOM_MASKS=1,2,512,1024,260,2056,4112,16480,458880,1605632
  echo "$SPIRE_CUSTOM_MASKS" >../phase4/masks.txt
  python -B -u -m spire.train --config ../phase4/mix.json --resume --resume-from ../phase4/init.pt >../phase4/mix.log 2>&1
  grep '^mix_by_env' ../phase4/mix.log
  ;;
paired|trained)
  test ! -e "phase4/$1"
  cd py
  pids=()
  for i in 0 1; do
    PYTHONPATH=. python -B "$root/scripts/eval_custom.py" "$i" "../phase4/$1" >"../phase4/$1-$i.log" 2>&1 &
    pids+=("$!")
  done
  wait "${pids[0]}"
  wait "${pids[1]}"
  ;;
*) exit 2 ;;
esac
