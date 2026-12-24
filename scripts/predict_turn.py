"""A10 turn forecasts, run from WSL spireteam/py with the evaluation venv."""
import json, socket, struct, sys, tempfile, time
from dataclasses import replace
from spire.actor import TorchPolicy, parse_lineup
from spire.evalpanel import load_policy_net
from spire.host import HostConfig, HostProcess, real_host_spec
from spire.proto import parse_frame, encode_step
from spire.gym import encode_fork, parse_forked, parse_hello, parse_fight_end, msg_type, MSG_FIGHT_END, PRACTICE_FLAGS
from spire.schema import ActionCol as A, CardCol as C, CreatureCol as M, CreatureKind, G, Kind, Table, Verb
import numpy as np

spec = real_host_spec("configs/hosts/linux_search.toml")
net, tok, version, _ = load_policy_net("../universal115.pt", weights="ema", vocab_path=spec.vocab, catalog_path=spec.catalog)
tok.config = replace(tok.config, removal_rule=True, removal_ratings="configs/removal-ratings.json", rules_mode="free", commit_select=True)
net.rules_mode = "free"
policy = TorchPolicy(net, tok, mode="greedy", version=version, use_graphs=True)

def choose(f, bots=False):
    samples = tok.encode_batch([f], sort=False).samples()
    z = policy.finish(policy.launch(samples, np.array([f.n_actions]))).logits[0,:f.n_actions]
    rows = np.arange(f.n_actions)
    if bots and f.kind == Kind.COMBAT:
        rows = rows[f.actions[:, A.SEAT] > 0]
    return int(rows[z[rows].argmax()])

def enemy_key(r):
    return int(r[M.MODEL_ID]), int(r[M.SLOT_ID]), int(r[M.MAX_HP])

def hp(f):
    enemies = {enemy_key(r): int(r[M.HP])
            for r in f.table(Table.CREATURES) if r[M.KIND] == CreatureKind.ENEMY and r[M.ALIVE]}

    assert len(enemies) == sum(r[M.KIND] == CreatureKind.ENEMY and r[M.ALIVE] for r in f.table(Table.CREATURES))
    return enemies

def recv(stream):
    n, = struct.unpack("<I", stream.read(4))
    return stream.read(n)

def simulate(root, seed, first=None):
    start = time.perf_counter()
    host._send(encode_fork(root.step_id, (seed,), 0, 1, path, PRACTICE_FLAGS))
    parse_forked(host._recv(10))
    with listener.accept()[0] as sock, sock.makefile("rb") as stream:
        sock.settimeout(10)
        parse_hello(recv(stream))
        f = parse_frame(recv(stream))
        assert np.array_equal(root.actions, f.actions) and hp(f) == hp(root)
        before = hp(f)
        for i in range(60):
            if first is not None and i == 0:
                row = first
            elif f.kind == Kind.COMBAT and not (f.actions[:, A.SEAT] > 0).any():
                after = hp(f)
                break
            else:
                row = choose(f, True)
            sock.sendall(encode_step(f.step_id, row))
            data = recv(stream)
            if msg_type(data) == MSG_FIGHT_END:
                end = parse_fight_end(data)
                recv(stream)
                assert end.outcome == 1
                after = {}
                if first is not None and i == 0:
                    before = {}
                break
            f = parse_frame(data)
            assert f.gvals[G.COMBAT_ROUND] == root.gvals[G.COMBAT_ROUND]
            if first is not None and i == 0:
                before = hp(f)
        else:
            raise RuntimeError("action limit")
    assert after.keys() <= before.keys() <= hp(root).keys(), (hp(root), before, after)
    return [[before.get(k,0), after.get(k,0)] for k in hp(root)], round((time.perf_counter()-start)*1000,2)

def probe(f, n, seed, t):
    cards = f.table(Table.CARDS)
    moves = {}
    strikes = []
    enemies = list(hp(f))
    for i, a in enumerate(f.actions):
        if a[A.SEAT] == 0 and a[A.VERB] == Verb.PLAY_CARD:
            name = tok.vocab.name("card", int(cards[a[A.SRC_ROW],C.CARD_ID]))
            for prefix in ("STRIKE_", "DEFEND_"):
                if name.startswith(prefix):
                    moves.setdefault(prefix[:-1], i)
    key = 10000*seed+t
    out = dict(n=n, seed=seed, t=t, floor=f.gvals[G.TOTAL_FLOOR], round=f.gvals[G.COMBAT_ROUND])
    out["pred"], out["ms"] = simulate(f, key)
    # Aim a basic strike at the smallest positive forecast remainder.
    for i, a in enumerate(f.actions):
        if a[A.SEAT] == 0 and a[A.VERB] == Verb.PLAY_CARD and a[A.TGT_ROW] >= 0:
            if tok.vocab.name("card", int(cards[a[A.SRC_ROW],C.CARD_ID])).startswith("STRIKE_"):
                r = f.table(Table.CREATURES)[a[A.TGT_ROW]]
                idx = enemies.index(enemy_key(r))
                left = out["pred"][idx][1]
                strikes.append((left or 99999, i))
    if strikes:
        moves["STRIKE"] = min(strikes)[1]
    for label, action in dict(idle=None, **moves).items():
        out[label], _ = simulate(f, key+5000, action)
    print(json.dumps(out))

def run(probe):
    global host, listener, path
    with tempfile.TemporaryDirectory() as tmp, socket.socket(socket.AF_UNIX) as listener, HostProcess(
            HostConfig(command=spec.command, env=spec.process_env(), max_restarts=0, name="forecast")) as host:
        path = tmp+"/s"
        listener.bind(path)
        listener.listen()
        listener.settimeout(10)
        for j in range(int(sys.argv[1])):
            for n in (1,2,3):
                seed = 9100+j
                bots = ["SILENT","DEFECT","NECROBINDER","REGENT"]
                lineup = "+".join(["IRONCLAD"]+[bots[(j+k)%4] for k in range(n)])
                f = host.reset(seed, parse_lineup(lineup,tok.vocab), 10, flags=15131)
                seen = set()
                while not f.is_terminal and len(seen)<int(sys.argv[2]):
                    if seen and not f.gvals[G.IN_COMBAT]:
                        break
                    if f.step_id > 180:
                        raise RuntimeError("episode limit")
                    if f.kind == Kind.COMBAT:
                        turn = f.gvals[G.TOTAL_FLOOR], f.gvals[G.COMBAT_ROUND]
                        seats = f.actions[:,A.SEAT]
                        if turn not in seen and (seats==0).any() and (seats>0).any():
                            seen.add(turn)
                            mobs = [enemy_key(r) for r in f.table(Table.CREATURES)
                                    if r[M.KIND] == CreatureKind.ENEMY and r[M.ALIVE]]
                            if len(mobs) == len(set(mobs)):
                                probe(f,n,seed,len(seen))
                            else:
                                print("ambiguous", n, seed, turn, file=sys.stderr)
                    f = host.step(choose(f))
    policy.close()

if __name__ == "__main__":
    run(probe)
