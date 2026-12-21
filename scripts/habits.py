"""Four Necrobinders, A0. Counts wasted plays and how much team-mates' decks change card picks."""
from collections import Counter
from contextlib import ExitStack
from dataclasses import replace
import json, sys
from pathlib import Path
import numpy as np
from spire.actor import Actor, ActorConfig, EpisodeJob, TorchPolicy, parse_lineup
from spire.evalpanel import load_policy_net
from spire.host import HostConfig, HostProcess, real_host_spec
from spire.proto import parse_frame
from spire.schema import ActionCol as A, CardCol as C, CreatureCol as M, IntentCol as I, G, Kind, Table, Verb, Zone

name, ckpt, n_games = sys.argv[1], sys.argv[2], int(sys.argv[3])
lineup = "+".join(["NECROBINDER"] * 4)
spec = real_host_spec("configs/hosts/linux_lowmem.toml")
net, tok, version, _ = load_policy_net(ckpt, weights="ema", vocab_path=spec.vocab, catalog_path=spec.catalog)
tok.config = replace(tok.config, removal_ratings="configs/removal-ratings.json", rules_mode="free", commit_select=True)
policy = TorchPolicy(net, tok, mode="greedy", version=version)
probe = TorchPolicy(net, tok, mode="greedy", version=version, use_graphs=False)
cat = {int(k): v[0] for k, v in json.loads(spec.catalog.read_text())["categories"]["card"].items() if v}
cname = lambda i: tok.vocab.name("card", int(i))
pool = [i for i, c in cat.items() if c["character"] == "NECROBINDER" and c["rarity"] in ("Common", "Uncommon", "Rare")
        and c["multiplayer_constraint"] == "None"]
doom = [i for i in pool if "Doom" in (cat[i].get("text") or "")]
plain = [i for i in pool if i not in doom]
team = {i for i, c in cat.items() if c["multiplayer_constraint"] == "MultiplayerOnly"}
itypes = json.loads(spec.vocab.read_text())["categories"]["enum:IntentType"]["entries"]
strikes = {itypes.index("Attack"), itypes.index("DeathBlow")}
unknown = {itypes.index(k) for k in ("Hidden", "Unknown", "<UNK>")}
stats, rng, results = Counter(), np.random.default_rng(7), []
pending = {}


def variant(frame, seat, own, choices):
    buf = bytearray(frame.payload)
    words = np.frombuffer(buf, np.int32)
    cards = frame.table(Table.CARDS)
    width, off = cards.shape[1], frame.offsets[Table.CARDS]
    rows = [i for i in np.flatnonzero(cards[:, C.ZONE] == Zone.DECK)
            if (cards[i, C.SEAT] == seat) == own and cat.get(int(cards[i, C.CARD_ID]), {}).get("rarity") in ("Common", "Uncommon", "Rare")]
    for i in rows:
        words[off + i * width + C.CARD_ID] = int(rng.choice(choices))
    return parse_frame(bytes(buf)), len(rows)


def picks(frame, choice):
    cards = frame.table(Table.CARDS)
    seat = int(frame.actions[choice, A.SEAT])
    offers = [(r, int(cards[int(a[A.SRC_ROW]), C.CARD_ID])) for r, a in enumerate(frame.actions) if a[A.VERB] == Verb.PICK_OFFER_CARD]
    if len(offers) < 2:
        return
    chosen = {r: c for r, c in offers}.get(choice)
    for _, c in offers:
        if c in team:
            stats["team_offered"] += 1
            stats["team_picked"] += c == chosen
        if c in doom:
            stats["doom_offered"] += 1
            stats["doom_picked"] += c == chosen
    kinds = [("ally_any", False, pool), ("own_any", True, pool), ("ally_doom", False, doom), ("ally_plain", False, plain),
             ("own_doom", True, doom), ("own_plain", True, plain)]
    frames, counts = [frame], []
    for _, own, choices in kinds:
        f, n = variant(frame, seat, own, choices)
        frames.append(f); counts.append(n)
    if min(counts) < 4:
        return
    samples = tok.encode_batch(frames, sort=False).samples()
    out = probe.finish(probe.launch(samples, np.full(len(frames), frame.n_actions)))
    z = out.logits[:, :frame.n_actions].astype(np.float64)
    z = np.where(np.isfinite(z), z, -1e9)
    p = np.exp(z - z.max(1, keepdims=True)); p /= p.sum(1, keepdims=True)
    stats["probed"] += 1
    for k, (label, *_ ) in enumerate(kinds[:2], 1):
        stats[label + "_flips"] += p[k].argmax() != p[0].argmax()
        stats[label + "_tv_milli"] += int(500 * np.abs(p[k] - p[0]).sum())
    d = [r for r, c in offers if c in doom]
    if d:
        stats["doom_probed"] += 1
        for k, (label, *_ ) in enumerate(kinds[2:], 3):
            stats[label + "_milli"] += int(1000 * p[k][d].sum())


def settle(env, frame=None):
    """Did the enemy lose HP later in the same player turn?"""
    still = []
    for item in pending.get(env, []):
        if frame is None:
            stats["absorbed_wasted"] += 1
            continue
        m = frame.table(Table.CREATURES)
        row = [r for r in m if (r[M.POS], r[M.MODEL_ID], r[M.SLOT_ID], r[M.MAX_HP]) == item["key"]]
        if not row or row[0][M.HP] < item["hp"] or not row[0][M.ALIVE]:
            stats["absorbed_but_broken_later"] += 1
        elif turn(frame) != item["turn"]:
            stats["absorbed_wasted"] += 1
        else:
            still.append(item)
    pending[env] = still


def turn(frame):
    return int(frame.gvals[G.TOTAL_FLOOR]), int(frame.table(Table.SEATS)[:, 20].max())


def observe(env, frame, choice):
    settle(env, frame)
    a = frame.actions[choice]
    if frame.gvals[G.KIND] == Kind.CARD_REWARD:
        picks(frame, choice)
        return
    if a[A.VERB] != Verb.PLAY_CARD or a[A.TGT_ROW] < 0:
        return
    cards, mobs, intents = (frame.table(t) for t in (Table.CARDS, Table.CREATURES, Table.INTENTS))
    card, target = cat.get(int(cards[a[A.SRC_ROW], C.CARD_ID])), mobs[a[A.TGT_ROW]]
    if not card or card["target_type"] != "AnyEnemy":
        return
    same = frame.actions[(frame.actions[:, A.VERB] == Verb.PLAY_CARD) & (frame.actions[:, A.SRC_ROW] == a[A.SRC_ROW])]
    targets = [int(r) for r in same[:, A.TGT_ROW] if r >= 0]
    def attacks(row):
        kinds = {int(i[I.INTENT_TYPE]) for i in intents if i[I.OWNER_ROW] == row}
        return None if kinds & unknown or not kinds else bool(kinds & strikes)
    if cname(cards[a[A.SRC_ROW], C.CARD_ID]) in ("DARK_SHACKLES", "ENFEEBLING_TOUCH"):
        hit = attacks(int(a[A.TGT_ROW]))
        stats["weaken"] += 1
        if hit is False:
            stats["weaken_idle"] += 1
            stats["weaken_idle_other_attacker"] += any(attacks(t) for t in targets)
    if card["type"] == "Attack" and len(targets) > 1:
        blocked = [t for t in targets if mobs[t, M.BLOCK] > 0]
        if blocked and len(blocked) < len(targets):
            stats["mixed_block_attacks"] += 1
            if a[A.TGT_ROW] in blocked:
                stats["into_block"] += 1
                pending.setdefault(env, []).append(dict(hp=int(target[M.HP]), turn=turn(frame),
                    key=tuple(int(target[c]) for c in (M.POS, M.MODEL_ID, M.SLOT_ID, M.MAX_HP))))


class Jobs:
    left = [f"HABT0000{i:04d}" for i in range(n_games)]
    @property
    def exhausted(self): return not self.left
    def next_job(self, env_id):
        if self.left:
            seed = self.left.pop(0)
            return EpisodeJob(parse_lineup(lineup, tok.vocab), lineup, 0, seed, seed)


def complete(record):
    settle(record.env)
    d = record.as_dict(); results.append(d.get("result"))
    print(len(results), d.get("result"), d.get("floor"), flush=True)


with ExitStack() as stack:
    hosts = [stack.enter_context(HostProcess(HostConfig(command=spec.command, env=spec.process_env(), max_restarts=0,
             name=f"h{i}", log_path=f"../classic/{name}-{i}.log"))) for i in range(min(8, n_games))]
    Actor(hosts, policy, tok, Jobs(), ActorConfig(mode="eval", max_batch=16, reset_flags=15131),
          on_episode=complete, on_decision=observe).run()
text = json.dumps(dict(results=Counter(map(str, results)), **stats), indent=1, default=int)
Path(f"../classic/{name}.json").write_text(text)
print(text)
for p in (policy, probe): p.close()
