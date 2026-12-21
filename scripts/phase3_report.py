"""Check the paired Blitz evaluation, shop use, treasure rounds and PPO smoke test."""
import ast
import csv
import json
import re
import sys
from collections import Counter
from itertools import product
from pathlib import Path

import torch

work, dest = map(Path, sys.argv[1:])
phase = work / "phase3"
panel = json.loads(Path(__file__).with_name("phase3.json").read_text())
checks = json.loads((phase / "check.json").read_text())
assert checks["rejected_blitz_a6"] and len(checks["checked"]) == 24
report = {"inputs": checks}
games = []
for strategy in ("model", "priority"):
    folder = phase / "final" / strategy
    summary = json.loads((folder / "summary.json").read_text())
    assert not summary["partial"] and not summary["games_at_cap"]
    assert summary["info"]["version"] == 3734 and summary["info"]["reset_flags"] == 15131
    expected = set(product(panel["seeds"], panel["lineups"], range(6)))
    assert len(expected) == summary["games"] == 36
    log, = (folder / panel["name"]).glob("*.episodes.jsonl")
    rows = list(map(json.loads, log.read_text().splitlines()))
    for row in rows:
        expected.remove((row["seed"], row["lineup"], row["ascension"]))
        assert row["result"] in ("win", "loss") and not row["abort_reason"]
        if row["result"] == "win":
            assert row["floor"] == 24 and row["bosses_won"] == 3
        games.append(dict(strategy=strategy, **row))
    assert not expected
    logs = [p.read_text() for p in (folder / "host-logs").glob("*.stderr.log")]
    assert len(logs) == 16 and all("BLITZ MODE" in s for s in logs)
    trace = "\n".join(logs)
    rounds = Counter(re.findall(r"\[blitz\] treasure final=(\w+)", trace))
    assert rounds["False"] == rounds["True"] > 0
    report[strategy] = dict(
        wins=sum(r["result"] == "win" for r in rows),
        wins_by_level=[sum(r["result"] == "win" for r in rows if r["ascension"] == a) for a in range(6)],
        decisions=summary["decisions"], seconds=summary["seconds"],
        treasure_rounds=rounds,
        choices_left=Counter(re.findall(r"\[blitz\] leave seat=\d+ remaining=(\d+)", trace)),
        purchases=Counter(re.findall(r"\[blitz\] purchase (\w+) ok=True", trace)),
        cancelled=trace.count("ok=False"),
        unknown_shop_types=sorted(set(re.findall(r"UNRECOGNISED:(BlitzMerchant\w+)", trace))))
assert not report["priority"]["unknown_shop_types"]

run = work / "runs/phase3-mix"
for i in range(4):
    log = (run / f"host-logs/a0-h{i:02d}.stderr.log").read_text()
    assert ("BLITZ MODE" in log) == bool(i % 2)
batches = []
for line in (phase / "mix.log").read_text().splitlines():
    if line.startswith("mix_by_env "):
        counts = Counter()
        for env, size in ast.literal_eval(line.split(" ", 1)[1]):
            counts["blitz" if env % 2 else "standard"] += size
        batches.append(dict(counts))
assert len(batches) == 2 and all(len(b) == 2 for b in batches)
ck = torch.load(run / "ckpt/latest.pt", map_location="cpu", weights_only=False)
assert ck["counters"]["updates"] == 2
assert ck["counters"]["samples_seen"] == sum(sum(b.values()) for b in batches)
assert all(torch.isfinite(v).all() for v in ck["model"].values())
report["training"] = dict(batches=batches, counters=ck["counters"])
dest.mkdir(parents=True, exist_ok=True)
fields = "strategy seed lineup ascension result floor bosses_won seat_deaths decisions seconds abort_reason".split()
with (dest / "games.csv").open("w", newline="") as f:
    writer = csv.DictWriter(f, fields, extrasaction="ignore")
    writer.writeheader()
    writer.writerows(sorted(games, key=lambda r: tuple(r[k] for k in fields[:4])))
(dest / "summary.json").write_text(json.dumps(report, indent=2) + "\n")
