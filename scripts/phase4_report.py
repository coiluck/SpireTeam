"""Validate paired runs and export the underlying games and cross-class card counts."""
import ast
import csv
import json
import sys
from collections import Counter
from pathlib import Path
import torch

work, out = map(Path, sys.argv[1:])
p = work / "phase4"
run = work / "runs/phase4-mix"
panel = json.loads((work / "eval/panels/phase4.json").read_text())
bits = panel["bits"]
hold = {sum(1 << bits.index(k) for k in group) for group in panel["holdout"]}
train = list(map(int, (p / "masks.txt").read_text().strip().split(",")))
assert not hold.intersection(train) and all(not m & (1 << 13) for m in train)
assert not {json.loads(s)["seed"] for s in (run / "episodes.jsonl").read_text().splitlines()}.intersection(panel["seeds"])
state = json.loads((run / "train_state.json").read_text())
assert state["updates"] == 3 and not state["errors"] and not state["aborted"]
counts = Counter()
for line in (p / "mix.log").read_text().splitlines():
    if line.startswith("mix_by_env "):
        for env, n in ast.literal_eval(line.split(" ", 1)[1]):
            counts[env] += n
assert sum(counts.values()) == state["samples_seen"] and set(counts) == set(range(12))
model = torch.load(run / "ckpt/latest.pt", map_location="cpu", weights_only=True)["model"]
assert all(torch.isfinite(t).all() for t in model.values())
weights = model["custom_proj.weight"].abs().amax(0).tolist()
assert [i for i, w in enumerate(weights) if w == 0] == [13]
summary = dict(training=dict(samples=dict(zip(["standard", "blitz", *train], map(counts.get, range(12)))),
                             max_abs_by_column=weights, seconds=state["elapsed"], updates=state["updates"]))
games, cards = [], []
keys = ["offers", "picked", "registered", "playable_frames", "played"]
for stage in ("paired", "trained"):
    rows = [json.loads(s) for f in (p / stage).glob("*.jsonl") for s in f.read_text().splitlines()]
    masks = hold if stage == "trained" else hold | {0} | {1 << i for i in range(21)}
    assert Counter((r["mask"], r["seed"]) for r in rows) == Counter((m, s) for m in masks for s in panel["seeds"])
    for r in sorted(rows, key=lambda r: (r["mask"], r["seed"])):
        assert r["result"] in ("win", "loss") and r["lineup"] == panel["lineups"][0] and r["ascension"] == 5
        assert r["version_last"] == (3 if stage == "trained" else 3734)
        m = r["mask"]
        label = stage + ("_holdout" if m in hold else "_single" if m else "_off")
        tag = dict(group=label, mask=m, seed=r["seed"])
        totals = {k: sum(x.get(k, 0) for x in r["cross"]) for k in keys}
        games.append(dict(**tag, modifiers="+".join(b for i,b in enumerate(bits) if m >> i & 1),
                          result=r["result"], floor=r["floor"], decisions=r["decisions"], **totals))
        for x in r["cross"]:
            cards.append(dict(**tag, **{k:x.get(k, 0) for k in ["seat", "owner", "card", *keys]}))
        summary.setdefault(label, Counter()).update(games=1, wins=int(r["result"] == "win"),
                                                   decisions=r["decisions"], **totals)
out.mkdir(parents=True, exist_ok=True)
for name, data in [("games", games), ("cards", cards)]:
    with (out / (name + ".csv")).open("w", newline="") as file:
        writer = csv.DictWriter(file, fieldnames=list(data[0]), lineterminator="\n")
        writer.writeheader()
        writer.writerows(data)
(out / "summary.json").write_text(json.dumps(summary, indent=2) + "\n")
(out / "initial.json").write_bytes((p / "initial.json").read_bytes())
print(json.dumps(summary))
