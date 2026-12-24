"""Summarize JSONL from predict_turn.py. Compare HP after capping damage at remaining HP."""
import json
import math
import statistics
import sys

rows = [json.loads(line) for line in open(sys.argv[1])]
assert len(rows) == len({(r["seed"], r["n"], r["floor"], r["round"]) for r in rows})
for n in (1, 2, 3, 0):
    group = [r for r in rows if not n or r["n"] == n]
    ms = sorted(r["ms"] for r in group)
    print("bots", n or "all", "turns", len(ms), "ms median/p95/max",
          statistics.median(ms), ms[math.ceil(.95*len(ms))-1], max(ms))
    for action in ("idle", "STRIKE", "DEFEND"):
        shortfall = []
        errors, kills, joint, changed, exact = [], [], [], [], []
        for r in group:
            if action not in r:
                continue
            turn, diff = [], []
            for (hp, left), (before, after), (_, idle) in zip(r["pred"], r[action], r["idle"], strict=True):
                if before <= 0:
                    continue
                expected = max(0, before - (hp-left))
                shortfall.append(max(0, after-expected))
                turn.append(abs(expected-after))
                diff.append(after != max(0, before-(hp-idle)))
                if left == 0:
                    kills.append(after == 0)
                elif expected == 0 and left < hp:
                    joint.append(after == 0)
                    if n == 0:
                        print("combo",r["seed"],r["n"],r["round"],hp,left,before,after)
            if turn:
                errors.extend(turn)
                exact.append(not any(turn))
                changed.append(any(diff))
        print(action, "enemy", errors.count(0), len(errors), "MAE", round(statistics.mean(errors),2),
              "turn", sum(exact),len(exact),"kills",sum(kills),len(kills),"combo",sum(joint),len(joint),
              "changed vs idle",sum(changed), "overestimated", sum(v>0 for v in shortfall),max(shortfall))
