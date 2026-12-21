"""Run from SpireNet py/ with PYTHONPATH=. after phase2.sh registers the panels."""
import os
import json
from pathlib import Path

from spire.actor import seed_to_wire
from spire.evalpanel import load_policy_net
from spire.host import HostConfig, HostProcess, real_host_spec
from spire.schema import G
from spire.train import panel_seeds

panels = [json.loads(Path(f"../eval/panels/phase2-{i}.json").read_text()) for i in range(2)]
seeds = {s for p in panels for s in p["seeds"]}
assert len(seeds) == 4 and seeds <= panel_seeds()
spec = real_host_spec("configs/hosts/linux_lowmem.toml")
net, tok, version, _ = load_policy_net("../universal115.pt", device="cpu",
                                       vocab_path=spec.vocab, catalog_path=spec.catalog)
panel = panels[0]
checks = []
with HostProcess(HostConfig(command=spec.command, env={**os.environ, **spec.env})) as host:
    for lineup in panel["lineups"]:
        ids = [tok.vocab["character"].index[name] for name in lineup.split("+")]
        for level in range(11):
            frame = host.reset(seed_to_wire(panel["seeds"][0]), ids, level, flags=15131)
            assert frame.gvals[G.ASCENSION] == level
            cond = tok.encode(frame).cond.tolist()
            assert cond[:2] == [level, len(ids)], (level, lineup, cond)
            checks.append([lineup, level, cond])
print(json.dumps(dict(version=version, excluded_seeds=sorted(seeds), checks=checks)))
