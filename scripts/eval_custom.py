"""Paired custom runs. Each host keeps its own modifier set across seeds."""
from dataclasses import replace
import json
import sys
from collections import Counter
from contextlib import ExitStack
from pathlib import Path

import numpy as np
from spire.actor import Actor, ActorConfig, EpisodeJob, TorchPolicy, parse_lineup
from spire.evalpanel import load_policy_net
from spire.host import HostConfig, HostProcess, real_host_spec
from spire.schema import ActionCol as A, CardCol as C, G, Kind, Table, Verb, Zone

panel = json.loads(Path(__file__).with_name("phase4.json").read_text())
bits = panel["bits"]
masks = [0] + [1 << i for i in range(21)]
masks += [sum(1 << bits.index(key) for key in group) for group in panel["holdout"]]
assert len(set(masks)) == 32
worker = int(sys.argv[1])
trained = Path(sys.argv[2]).name == "trained"
if trained:
    masks = masks[22:]
masks = masks[worker::2]
out = Path(sys.argv[2])
out.mkdir(exist_ok=True, parents=True)
spec = real_host_spec("configs/hosts/linux_lowmem.toml")
net, tok, version, _ = load_policy_net("../runs/phase4-mix/ckpt/latest.pt" if trained else "../universal115.pt", weights="online" if trained else "ema", vocab_path=spec.vocab, catalog_path=spec.catalog)
tok.config = replace(tok.config, removal_ratings="configs/removal-ratings.json", rules_mode="free", commit_select=True)
policy = TorchPolicy(net, tok, mode="greedy", version=version)
catalog = json.loads(spec.catalog.read_text())["categories"]["card"]
owners = {int(k): v[0].get("character") for k, v in catalog.items() if v}
lineup = panel["lineups"][0]
seats = lineup.split("+")
traces = [dict() for _ in masks]


class Jobs:
    def __init__(self):
        self.pending = [list(panel["seeds"]) for _ in masks]

    @property
    def exhausted(self):
        return not any(self.pending)

    def next_job(self, env_id):
        if self.pending[env_id]:
            seed = self.pending[env_id].pop(0)
            return EpisodeJob(parse_lineup(lineup, tok.vocab), lineup, 5, seed, str(masks[env_id]))


def observe(env, frame, choice):
    assert frame.gvals[G.CUSTOM_RULES] == ((1 << 21) | masks[env])
    cards = frame.table(Table.CARDS)
    trace = traces[env]
    verb, seat, _, src = map(int, frame.actions[choice, :4])
    if frame.gvals[G.KIND] == Kind.CARD_REWARD:
        for i in np.flatnonzero(cards[:, C.ZONE] == Zone.OFFER):
            cid = int(cards[i, C.CARD_ID])
            owner = owners.get(cid)
            if owner not in bits[8:14] or owner == seats[seat]:
                continue
            item = trace.setdefault((seat, cid), Counter())
            item["offers"] += 1
            if verb == Verb.PICK_OFFER_CARD and i == src:
                item["picked"] += 1
                item["pending"] += 1
                item["before"] = deck_count(cards, seat, cid)
    for (s, cid), item in trace.items():
        if item["pending"] and deck_count(cards, s, cid) > item["before"]:
            item["registered"] += 1
            item["pending"] = 0
        if not item["registered"] or s != seat:
            continue
        playable = frame.actions[frame.actions[:, A.VERB] == Verb.PLAY_CARD, A.SRC_ROW]
        if len(playable) and np.any(cards[playable, C.CARD_ID] == cid):
            item["playable_frames"] += 1
        if verb == Verb.PLAY_CARD and cards[src, C.CARD_ID] == cid:
            item["played"] += 1


def deck_count(cards, seat, cid):
    match = (cards[:, C.ZONE] == Zone.DECK) & (cards[:, C.SEAT] == seat) & (cards[:, C.CARD_ID] == cid)
    return int(cards[match, C.COUNT].sum())


def complete(record):
    data = record.as_dict()
    trace = traces[record.env]
    data["mask"] = masks[record.env]
    data["cross"] = [dict(seat=seats[s], card=tok.vocab.name("card", cid), owner=owners[cid], **counts)
                     for (s, cid), counts in trace.items()]
    print(json.dumps(data), file=results, flush=True)
    trace.clear()


with ExitStack() as stack:
    results = stack.enter_context((out / f"{worker}.jsonl").open("x"))
    hosts = [stack.enter_context(HostProcess(HostConfig(
        command=(*spec.command, "--custom", str(mask)), env=spec.process_env(), max_restarts=0,
        name=f"custom-{mask}", log_path=str(out / f"{mask}.log")))) for mask in masks]
    actor = Actor(hosts, policy, tok, Jobs(), ActorConfig(mode="eval", max_batch=16, reset_flags=15131),
                  on_episode=complete, on_decision=observe)
    actor.run()
policy.close()
