"""Check forecast placement and guest delivery in a Universal Run-Lab log directory."""
from pathlib import Path
import math
import re
import statistics
import sys

folder = Path(sys.argv[1])
host = (folder / ("host.log" if (folder / "host.log").exists() else "local.log")).read_text(encoding="utf-8")
result = r"revision=(\d+) damage=([0-9=,]*) bars=(\d+)"
applied = re.findall(r"Forecast (\d+)ms " + result, host)
expired = host.count("Forecast expired")
assert applied and any(int(bars) for _, _, _, bars in applied), "No HP bar received a forecast"
for _, revision, damage, bars in applied:
    pairs = [item.split("=") for item in damage.split(",") if item]
    assert len({key for key, _ in pairs}) == len(pairs), revision
    assert sum(int(value) > 0 for _, value in pairs) == int(bars), revision
for path in folder.glob("client*.log"):
    guest = path.read_text(encoding="utf-8")
    shown = re.findall("Forecast guest " + result, guest)
    assert any(int(bars) for _, _, bars in shown), f"{path.name} received no damage"
    assert set(shown) <= {row[1:] for row in applied}, f"{path.name} disagrees with host"
    assert not re.search(r"Forecast \d+ms", guest), "Guest performed inference"
    print(path.name, len(shown), "matching updates")
times = sorted(int(row[0]) for row in applied)
print(len(times), "applied, median", statistics.median(times), "ms, p95",
      times[math.ceil(.95 * len(times)) - 1], "ms,", expired, "expired,", host.count("Forecast skipped"), "skipped")
