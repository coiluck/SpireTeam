"""Paired first-fight branches. Run with the same arguments as predict_turn."""
import json
import numpy as np
import predict_turn as p
from predict_turn import A, C, M, G, Table, Verb, CreatureKind, Kind, enemy_key, hp, tok


def attack(f, row):
    a = f.actions[row]
    if f.kind != Kind.COMBAT or a[A.SEAT] <= 0 or a[A.VERB] != Verb.PLAY_CARD or a[A.TGT_ROW] < 0:
        return None
    target = f.table(Table.CREATURES)[a[A.TGT_ROW]]
    if target[M.KIND] != CreatureKind.ENEMY:
        return None
    c = f.table(Table.CARDS)[a[A.SRC_ROW]]
    return (int(a[A.SEAT]), tok.vocab.name("card", int(c[C.CARD_ID])),
            int(c[C.UPGRADE_LEVEL]), enemy_key(target))


def branch(root, seed, first=None, plan=None):
    p.host._send(p.encode_fork(root.step_id, (seed,), 0, 1, p.path, p.PRACTICE_FLAGS))
    p.parse_forked(p.host._recv(10))
    with p.listener.accept()[0] as sock, sock.makefile("rb") as stream:
        sock.settimeout(15)
        p.parse_hello(p.recv(stream))
        f = p.parse_frame(p.recv(stream))
        assert np.array_equal(root.actions, f.actions) and hp(root) == hp(f)
        keys = list(hp(root))
        def health():
            current = hp(f)
            assert current.keys() <= set(keys)
            return [current.get(k, 0) for k in keys]
        before = health()
        after = None
        used = []
        pending = list(plan or [])
        overrides = 0
        for i in range(300):
            if after is None and f.kind == Kind.COMBAT and not (f.actions[:, A.SEAT] > 0).any():
                after = health()
                if first is None:
                    return after, used
            if after is None:
                assert f.gvals[G.COMBAT_ROUND] == root.gvals[G.COMBAT_ROUND]
            row = first if first is not None and i == 0 else p.choose(f, after is None)
            if after is None and not (first is not None and i == 0):
                if pending and f.kind == Kind.COMBAT:
                    legal = [attack(f, j) for j in range(f.n_actions)]
                    pick = next((a for a in pending if a in legal), None)
                    if pick:
                        if legal[row] != pick:
                            overrides += 1
                            row = legal.index(pick)
                        pending.remove(pick)
                a = attack(f, row)
                if a:
                    used.append(a)
            sock.sendall(p.encode_step(f.step_id, row))
            data = p.recv(stream)
            if p.msg_type(data) == p.MSG_FIGHT_END:
                end = p.parse_fight_end(data)
                p.recv(stream)
                assert end.outcome in (1, 2)
                if after is None:
                    assert end.outcome == 1
                    after = [0]*len(keys)
                    if first is not None and i == 0:
                        before = after
                if first is None:
                    return after, used
                return dict(before=before, after=after, used=used, overrides=overrides,
                            loss=[s.hp_fork-s.hp_end for s in end.seats], rounds=end.round_end,
                            win=end.outcome == 1, potions=sum(s.potions_used for s in end.seats))
            f = p.parse_frame(data)
            if first is not None and i == 0:
                before = health()
        raise RuntimeError("fight limit")


def probe(f, n, seed, t):
    key = 10000*seed+t
    enemies = list(hp(f))
    pred, plan = branch(f, key)
    moves = {}
    for i, a in enumerate(f.actions):
        if a[A.SEAT] != 0 or a[A.VERB] != Verb.PLAY_CARD:
            continue
        name = tok.vocab.name("card", int(f.table(Table.CARDS)[a[A.SRC_ROW], C.CARD_ID]))
        if name.startswith("STRIKE_"):
            idx = enemies.index(enemy_key(f.table(Table.CREATURES)[a[A.TGT_ROW]]))
            moves.setdefault("strike", []).append((pred[idx] or 99999, i))
        elif name.startswith("DEFEND_"):
            moves.setdefault("defend", []).append((0, i))
    for label, options in moves.items():
        first = min(options)[1]
        base = branch(f, key+5000, first)
        reserved = branch(f, key+5000, first, plan)
        assert base["before"] == reserved["before"]
        print(json.dumps(dict(n=n, seed=seed, t=t, move=label, enemies=enemies,
                              start=list(hp(f).values()), pred=pred, plan=plan, base=base, reserved=reserved)))


p.run(probe)
