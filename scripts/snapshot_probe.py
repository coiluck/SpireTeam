"""Compare forecasts from a copied combat state with full replay (needs snapshot-probe.patch).

Run from WSL spireteam/py with the evaluation venv:
  python snapshot_probe.py HOST_COMMAND... -- MCR_DIR OUT.jsonl FILE:CUT[,CUT..]|FILE:/STEP ...
Modes: R full replay, 0 NetFullCombatState plus a few basics, 1 adds number fields,
2 adds history, power data and temporary costs. MODES (default R2), SEEDS (default 0), LIMIT seconds.
"""
import base64, json, os, subprocess, sys, time

argv, sys.argv = sys.argv, sys.argv[:1]
from predict_turn import *

split = argv.index("--")
mcr, out, *specs = argv[split + 1:]
seeds = [int(x) for x in os.environ.get("SEEDS", "0").split(",")]
modes = os.environ.get("MODES", "R2")
limit = float(os.environ.get("LIMIT", "50"))
host = subprocess.Popen([*argv[1:split], "--replay-mcr", "--dir", mcr], stdin=subprocess.PIPE,
                        stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, errors="replace")
FIELDS = "file cut mode seed seats events decisions choices ready_ms copy_ms load_ms policy_ms total_ms before after plays notes".split()

def job(f, cut, mode, seed):
    print(f, cut, mode, seed, file=host.stdin, flush=True)
    frames = []
    for line in host.stdout:
        if line.startswith("OBS "):
            _, _, rows, b = line.split()
            fr = parse_frame(base64.b64decode(b))
            rows = np.array([int(x) for x in rows.split(",")])
            frames.append(fr.payload)
            samples = tok.encode_batch([fr], sort=False).samples()
            z = policy.finish(policy.launch(samples, np.array([fr.n_actions]))).logits[0, :fr.n_actions]
            print(int(rows[z[rows].argmax()]), file=host.stdin, flush=True)
        elif line.startswith("RESULT "):
            r = dict(zip(FIELDS, line.split()[1:]))
            for k in FIELDS[4:8]: r[k] = int(r[k])
            for k in FIELDS[8:13]: r[k] = float(r[k])
            return r, frames
        elif line.startswith("FAIL "):
            return dict(file=f, cut=cut, mode=mode, seed=seed, fail=line.strip()[5:600]), frames
    raise RuntimeError("host exit")

start = time.time()
same = bad = 0
with open(out, "w") as log:
    for spec in specs:
        f, cuts = spec.split(":")
        end = False
        for cut in range(0, 400, int(cuts[1:])) if cuts[0] == "/" else [int(c) for c in cuts.split(",")]:
            if end or time.time() - start > limit:
                if not end: print("time up at", f, cut)
                break
            for seed in seeds:
                truth = None
                for mode in modes:
                    r, frames = job(f, cut, mode, seed)
                    if mode == "R":
                        truth = r, frames
                    elif "after" in r and truth:
                        r["same"] = r["after"] == truth[0]["after"] and r["plays"] == truth[0]["plays"]
                        r["same_first_input"] = frames[:1] == truth[1][:1]
                        same += r["same"]; bad += not r["same"]
                    log.write(json.dumps(r) + "\n")
                    if mode == "R" and "fail" in r:  # past the last card, or the recording itself does not replay
                        end = any(x in r["fail"] for x in ("pass", "incomplete", "diverged"))
                        break
                    if mode == "R" and r["decisions"] == 0: break
print("same", same, "different", bad)
host.kill()
policy.close()
