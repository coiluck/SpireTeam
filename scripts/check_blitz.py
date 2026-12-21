"""Check game/seat/ascension propagation and reject out-of-range Blitz resets."""
import json
from pathlib import Path

from spire.actor import seed_to_wire
from spire.evalpanel import load_policy_net
from spire.host import ActionRejected, HostConfig, HostProcess, real_host_spec
from spire.schema import G
from spire.train import panel_seeds

panel = json.loads(Path("../eval/panels/phase3-blitz.json").read_text())
assert set(panel["seeds"]) <= panel_seeds()
spec = real_host_spec("../phase3/blitz.toml")
_, tok, version, _ = load_policy_net("../universal115.pt", device="cpu",
                                     vocab_path=spec.vocab, catalog_path=spec.catalog)
seed = seed_to_wire(panel["seeds"][0])
results = []
for mode, levels, path in [("Blitz", range(6), "../phase3/blitz.toml"),
                           ("Standard", [0, 10], "configs/hosts/linux_lowmem.toml")]:
    host = real_host_spec(path)
    mode_id = tok.vocab["enum:GameMode"].index[mode]
    with HostProcess(HostConfig(command=host.command, env=host.process_env())) as h:
        for lineup in panel["lineups"]:
            ids = [tok.vocab["character"].index[c] for c in lineup.split("+")]
            for level in levels:
                frame = h.reset(seed, ids, level, flags=15131)
                assert frame.gvals[G.GAME_MODE] == mode_id
                assert tok.encode(frame).cond.tolist()[:2] == [level, len(ids)]
                results.append([mode, mode_id, level, len(ids)])
        if mode == "Blitz":
            try:
                h.reset(seed, ids, 6, flags=15131)
            except ActionRejected:
                pass
            else:
                raise AssertionError("Blitz A6 was accepted")
print(json.dumps(dict(version=version, checked=results, rejected_blitz_a6=True)))
