"""Validate the complete Phase 2 grid and save one row per game."""
import csv
import json
import sys
from itertools import product
from pathlib import Path

scripts = Path(__file__).resolve().parent
source = Path(sys.argv[1])
dest = Path(sys.argv[2])
check = json.loads((source / "check.json").read_text())
rows = {}
summaries = []
for i in range(2):
    panel = json.loads((scripts / f"phase2-{i}.json").read_text())
    path = source / str(i)
    summary = json.loads((path / "summary.json").read_text())
    info = summary["info"]
    assert summary["panel"] == panel["name"] and not summary["partial"]
    assert info["version"] == check["version"] == 3734 and info["reset_flags"] == 15131
    assert info["weights"] == "ema" and info["mode"] == "greedy"
    assert not summary["games_at_cap"]
    expected = set(product(panel["seeds"], panel["lineups"], range(11)))
    assert len(expected) == summary["games"] == 66
    log, = (path / panel["name"]).glob("*.episodes.jsonl")
    for line in log.read_text().splitlines():
        row = json.loads(line)
        key = row["seed"], row["lineup"], row["ascension"]
        assert key in expected and key not in rows, key
        assert row["result"] in ("win", "loss") and not row["abort_reason"], row
        assert row["version_first"] == row["version_last"] == info["version"]
        expected.remove(key)
        rows[key] = row
    assert not expected, expected
    summaries.append(summary)

assert len(rows) == 132
assert {k[0] for k in rows} == set(check["excluded_seeds"])
assert {(name, level) for name, level, _ in check["checks"]} == {key[1:] for key in rows}
dest.mkdir(parents=True, exist_ok=True)
fields = "seed lineup ascension result floor bosses_won seat_deaths decisions seconds abort_reason".split()
with (dest / "games.csv").open("w", newline="") as f:
    writer = csv.DictWriter(f, fields, extrasaction="ignore")
    writer.writeheader()
    writer.writerows(rows[k] for k in sorted(rows))

def wins(games):
    return sum(r["result"] == "win" for r in games)

levels = []
for a in range(11):
    games = [r for r in rows.values() if r["ascension"] == a]
    record = {"ascension": a}
    for n in (2, 3, 4):
        subset = [r for r in games if r["lineup"].count("+") + 1 == n]
        assert len(subset) == 4
        record[f"wins_{n}p"] = wins(subset)
    record.update(wins=wins(games), games=len(games),
                  mean_floor=round(sum(r["floor"] for r in games) / len(games), 2))
    levels.append(record)

report = dict(games=len(rows), wins=wins(rows.values()), levels=levels,
              decisions=sum(r["decisions"] for r in rows.values()),
              worker_seconds=[s["seconds"] for s in summaries],
              settings=summaries[0]["info"])
assert report["decisions"] == sum(s["decisions"] for s in summaries)
(dest / "summary.json").write_text(json.dumps(report, indent=2) + "\n")
(dest / "inputs.json").write_text(json.dumps(check, indent=2) + "\n")
print(json.dumps(report))
