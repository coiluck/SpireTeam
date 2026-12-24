"""Summarize paired reservation results from reserve_turn.py."""
from collections import Counter
import json
import sys

rows = [json.loads(line) for line in open(sys.argv[1], encoding="utf8")]
print("pairs", len(rows), "boards", len({(r["seed"], r["n"], r["t"]) for r in rows}))
print("cards", Counter(a[1] for r in rows for a in r["plan"]))
for group in ("all", "strike", "defend", 1, 2, 3):
    subset = [r for r in rows if group in ("all", r["move"], r["n"])]
    print(group, len(subset))
    for mode in ("base", "reserved"):
        c = Counter()
        for r in subset:
            b = r[mode]
            used = list(b["used"])
            for a in r["plan"]:
                if b["before"][r["enemies"].index(a[-1])] == 0:
                    continue
                c["planned"] += 1
                if a in used:
                    c["played"] += 1
                    used.remove(a)
            exact = True
            for start, pred, before, after in zip(r["start"], r["pred"], b["before"], b["after"]):
                if not before:
                    continue
                left = max(0, before - (start - pred))
                exact &= left == after
                c["abs"] += abs(left-after)
                c["enemies"] += 1
                c["short"] += after > left
                if not left:
                    c["kill"] += after == 0
                    c["expected"] += 1
                    if pred:
                        c["combo"] += after == 0
                        c["combo_total"] += 1
            if any(b["before"]):
                c["evaluated"] += 1
                c["exact"] += exact
            c["loss"] += sum(b["loss"])
            c["human"] += b["loss"][0]
            c["wins"] += b["win"]
            c["rounds"] += b["rounds"]
            c["pots"] += b["potions"]
        print(mode, dict(c))
    delta = [sum(r["reserved"]["loss"])-sum(r["base"]["loss"]) for r in subset]
    print("overrides", sum(bool(r["reserved"]["overrides"]) for r in subset),
          "worse/same/better", sum(d>0 for d in delta), delta.count(0), sum(d<0 for d in delta),
          "range", min(delta), max(delta))
