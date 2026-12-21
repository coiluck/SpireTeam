"""Validate and pair the two Blitz A5 evaluations by lineup and seed."""
import csv
import json
import re
import sys
from collections import Counter
from itertools import product
from pathlib import Path

run, dest = map(Path, sys.argv[1:])
panel = json.loads(Path(__file__).with_name("blitz-shop.json").read_text())
keys = list(product(panel["lineups"], panel["seeds"]))
assert len(set(keys)) == len(keys) == 48
results, games = {}, {}
for strategy in ("model", "adaptive"):
    folder = run / strategy
    summary = json.loads((folder / "summary.json").read_text())
    assert not summary["partial"] and not summary["games_at_cap"]
    assert summary["games"] == len(keys) and summary["info"]["reset_flags"] == 15131
    assert summary["info"]["version"] == 3734 and summary["info"]["weights"] == "ema"
    log, = (folder / panel["name"]).glob("*.episodes.jsonl")
    rows = list(map(json.loads, log.read_text().splitlines()))
    games[strategy] = {(r["lineup"], r["seed"]): r for r in rows}
    assert len(rows) == len(keys) and games[strategy].keys() == set(keys)
    for r in rows:
        assert r["ascension"] == 5 and r["result"] in ("win", "loss") and not r["abort_reason"]
        if r["result"] == "win":
            assert r["floor"] == 24 and r["bosses_won"] == 3
    logs = [p.read_text() for p in (folder / "host-logs").glob("*.stderr.log")]
    assert len(logs) == 16 and all("BLITZ MODE" in s for s in logs)
    trace = "\n".join(logs)
    purchases = Counter(re.findall(r"\[blitz\] purchase (\w+) ok=True", trace))
    left = Counter(re.findall(r"\[blitz\] leave seat=\d+ remaining=(-?\d+)", trace))
    assert left and sum(purchases.values()) == sum((3 - int(k)) * v for k, v in left.items()) + 2 * purchases["TwoMoreChoices"]
    results[strategy] = dict(wins=sum(r["result"] == "win" for r in rows),
        games_with_deaths=sum(r["seat_deaths"] > 0 for r in rows),
        deaths=sum(r["seat_deaths"] for r in rows), purchases=purchases, choices_left=left,
        cancelled=trace.count("ok=False"), decisions=summary["decisions"])

pairs = []
for lineup, seed in keys:
    a, b = (games[s][lineup, seed] for s in ("model", "adaptive"))
    pairs.append([lineup, seed, a["result"], b["result"], a["floor"], b["floor"], a["seat_deaths"], b["seat_deaths"]])
results["paired"] = Counter(f"{r[2]}-{r[3]}" for r in pairs)
dest.mkdir(parents=True, exist_ok=True)
with (dest / "games.csv").open("w", newline="") as f:
    writer = csv.writer(f, lineterminator="\n")
    writer.writerow("lineup seed model adaptive model_floor adaptive_floor model_deaths adaptive_deaths".split())
    writer.writerows(pairs)
(dest / "summary.json").write_text(json.dumps(results, indent=2, sort_keys=True) + "\n")
