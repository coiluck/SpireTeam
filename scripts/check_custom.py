"""Exercise the initial game state of every legal singleton and pair."""
import json
import subprocess
from itertools import combinations
from pathlib import Path
from spire.actor import parse_lineup, seed_to_wire
from spire.evalpanel import load_policy_net
from spire.host import HostConfig, HostProcess, real_host_spec
from spire.schema import G
from spire.train import panel_seeds

bits = [1 << i for i in range(21)]
pairs = [a | b for a, b in combinations(bits, 2) if not (a & 19 and b & 19)]
masks = [0, *bits, *pairs]
assert len(masks) == 229
spec = real_host_spec("configs/hosts/linux_lowmem.toml")
dest = Path("../phase4")
with HostProcess(HostConfig(command=(*spec.command, "--custom", ",".join(map(str, masks))),
                            env=spec.process_env(), log_path=str(dest / "reset.log"))) as host:
    failed = []
    for mask in masks:
        f = host.reset(seed_to_wire("VM7VTTASL3D8"), [5, 10], 0, flags=15131)
        if f.is_terminal or f.gvals[G.CUSTOM_RULES] != (1 << 21) | mask:
            failed.append(mask)
    report = dict(tested=len(masks), failed=failed, masks=masks)
    (dest / "initial.json").write_text(json.dumps(report, indent=2))
    print("resets", len(masks), "failed", failed)
    assert not failed

assert set(json.loads(Path("../eval/panels/phase4.json").read_text())["seeds"]) <= panel_seeds()
for invalid in ("3", "17", "18", "-1", "2097152"):
    r = subprocess.run([*spec.command, "--custom", invalid], env=spec.process_env(),
                       capture_output=True, input=b"", timeout=15)
    assert r.returncode and b"non-conflicting" in r.stderr + r.stdout, (invalid, r.stderr[-200:])
_, tok, _, _ = load_policy_net("../universal115.pt", device="cpu", vocab_path=spec.vocab, catalog_path=spec.catalog)
lineups = ["IRONCLAD", *json.loads(Path(__file__).with_name("phase3.json").read_text())["lineups"]]
for mode, args in [("Standard", ()), ("Blitz", ("--blitz",))]:
    with HostProcess(HostConfig(command=(*spec.command, *args, "--custom", "1025"),
                                env=spec.process_env(), log_path=str(dest / "seats.log"))) as host:
        for lineup in lineups:
            ids = parse_lineup(lineup, tok.vocab)
            f = host.reset(seed_to_wire("VM7VTTASL3D8"), ids, 5, flags=15131)
            assert not f.is_terminal and f.gvals[G.CUSTOM_RULES] == (1 << 21) | 1025
            assert f.gvals[G.GAME_MODE] == tok.vocab["enum:GameMode"].index[mode]
            assert tok.encode(f).cond.tolist()[:2] == [5, len(ids)]
print("invalid masks rejected: 5, seat/mode checks: 8")
