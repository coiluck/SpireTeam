"""Check real game process snapshots, persisted journal and end-to-end co-op results."""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path
import re


def require(ok: object, why: str):
    if not ok:
        raise RuntimeError(why)


def match(pattern: str, log: str):
    hit = re.search(pattern, log)
    require(hit, f"Missing expected log line {pattern}")
    return hit


def digest(records: list[dict]) -> str:
    data = "|".join("{Number}:{Id}:{Floor}:{Turn}:{Text}".format(**n) for n in records)
    return hashlib.sha256(data.encode("utf-8")).hexdigest().upper()[:12]


def verify_events(args, host, logs, entries):
    require(args.floors == 5, "Use the four-event fixture with -Floors 5")
    seats = set(re.findall(r"Controlling \w+ AI=(\d+).*routes=Independent sharedEvents=Independent", host))
    require(len(seats) == args.mates, "Independent route and event settings were not applied")
    pattern = r"LAB event applied floor=(\d+) page=(\d+) player=(\d+) effect=(\d+)"
    effects = re.findall(pattern, host)
    require(len(effects) == 5 * (args.humans + args.mates), "Missing or duplicate event callback")
    for role, log in logs.items():
        require(sorted(effects) == sorted(re.findall(pattern, log)), f"{role} applied different event effects")
        require("Event waiting " not in log, f"{role} unresolved event")
    for seat in seats:
        actual = [(f, page, effect) for f, page, who, effect in effects if who == seat]
        require([x[:2] for x in actual] == [("1", "1"), ("1", "2"), ("2", "1"), ("2", "2"), ("3", "1")],
                f"{seat} skipped or repeated an event page")
        require([x[2] for x in actual[:4]] == ["0", "1", "0", "0"],
                f"{seat} incorrect follow, lethal guard or shared event")
        notes = [n["Text"] for n in entries if str(n["Id"]) == seat]
        for part, count in (("兼容处理 · 跟随房主", 3), ("兼容处理 · 随机选择", 2),
                            ("地图兼容 · 跟随真人", 1), ("全队结果", 3)):
            require(sum(part in t for t in notes) == count, f"{seat} unexpected journal count for {part}")
        match(rf"Map vote player={seat} .*compatibility=no-standard-route", host)
        match(rf"LAB event re-evaluated player={seat}\b", host)
        final = [n["Text"] for n in entries if str(n["Id"]) == seat and n["Floor"] == 4]
        require(any("公共事件" in t and "自主投票" in t for t in final) and all("兼容" not in t for t in final),
                "Did not return to independent voting on the next vanilla event")
    require(host.count("SpireNet Event ") == args.mates, "Unexpected model use on modded or vanilla event")
    print(f"Verified {len(effects)} event effects per peer, fallback route and restored independent votes")


def verify_chests(args, host, logs, entries):
    chests = args.floors - 1
    expected = chests * args.mates
    awards = re.findall(r"LAB awarded ([^\r\n]+)", host)
    require(len(awards) == chests, "Missing post-animation inventory")
    for peer in logs.values():
        require(awards == re.findall(r"LAB awarded ([^\r\n]+)", peer), "Peer disagrees on chest inventory")
    pattern = r"Treasure vote player=(\d+) index=(\d+) wants=(\w+)"
    votes = re.findall(pattern, host)
    results = re.findall(r"Treasure result player=(\d+) type=(\w+) wanted=(\w+)(?: actual=(\w+))?", host)
    if args.scenario == "empty":
        require(not votes and not results, "Voted or awarded a relic on an empty chest")
        require(len(set(awards)) == 1, "Inventory changed between empty chests")
        require(sum(n["Text"] == "宝箱中没有遗物" for n in entries) == expected, "Missing empty chest journal")
        return

    if args.scenario == "shortage":
        require(not votes and not results, "AI contested the only relic")
        require(sum(n["Text"] == "没有剩余遗物，放弃选择" for n in entries) == expected, "Missing pass in journal")
        return

    rounds = 2 if args.scenario == "rounds" else 1
    require(len(votes) == expected * rounds, "Missing or duplicate AI vote")
    require(len(results) == expected * rounds, "Missing or duplicate award result")
    if args.scenario == "early":
        for peer in logs.values():
            early = re.findall(r"LAB first human vote floor=(\d+) index=\d+ beforeAI=True", peer)
            require(early == [str(i) for i in range(1, chests + 1)], "Human didn't vote first on every floor")
    if args.scenario in {"rolls", "rounds"}:
        for peer in logs.values():
            require(peer.count("LAB human pick ") == chests * rounds, "A human did not get to pick in every round")

    # Humans always pick first. An AI takes what is left and never causes a roll.
    require(all(kind == "OnlyOnePlayerVoted" and wanted == actual for _, kind, wanted, actual in results),
            "AI contested a relic")
    for floor, snapshot in enumerate(awards, start=1):
        size = args.mates * rounds
        group = slice((floor - 1) * size, floor * size)
        picked = {(seat, relic) for seat, _, relic in votes[group]}
        require(len(picked) == len({relic for _, relic in picked}) == size, f"Duplicate AI picks on floor {floor}")
        require(picked == {(seat, actual) for seat, _, _, actual in results[group]}, f"Wrong awards on floor {floor}")
        inventory = dict(pair.split("=", 1) for pair in snapshot.split(" / "))
        for seat, _, relic in votes[group][-args.mates:]:
            require(inventory[seat] == relic, "Award missing from inventory")
            notes = [n["Text"] for n in entries if str(n["Id"]) == seat and n["Floor"] == floor]
            titles = [t.removeprefix("宝箱首选  ") for t in notes if t.startswith("宝箱首选  ")]
            require(len(titles) == rounds and " / ".join("获得遗物  " + t for t in titles) in notes, "Missing pick or award in journal")


def verify_split(args, host, logs):
    for kind, mine, bots in (
            ("map", r"LAB split map to=([^\r\n]+)", r"Map vote player={} .* to=(.+?) generation="),
            ("event", r"LAB split event floor=\d+ index=(\d+)", r"Event \S+ player={} page=\d+ shared=True -> (\S+)")):
        ballots = list(zip(*(re.findall(mine, log) for log in logs.values())))
        split = [b for b in ballots if len(set(b)) > 1]
        require(split, f"Humans never disagreed on a {kind} vote")
        for seat in re.findall(r"Controlling \w+ AI=(\d+)", host):
            votes = re.findall(bots.format(seat), host)
            require(len(votes) == len(ballots), f"{seat} cast {len(votes)} {kind} votes in {len(ballots)} ballots")
            if kind == "map":
                require(all(v in b for v, b in zip(votes, ballots)), f"{seat} did not copy a human route")
        print(f"{kind}: {len(split)} of {len(ballots)} ballots split between humans, AI voted last")


def verify_blitz(host):
    # Three free picks per shop, plus two for every extra-choices pick.
    for seat in re.findall(r"Controlling \w+ AI=(\d+)", host):
        shops = re.findall(rf"Blitz shop left player={seat} picked=(\d+) extra=(\d+) remaining=(-?\d+)", host)
        require(shops, f"{seat} never finished a Blitz shop")
        require(all(int(p) == 3 + 2 * int(e) and r == "0" for p, e, r in shops), f"{seat} left picks behind: {shops}")
        print(f"AI {seat} Blitz picks per shop: {[int(p) for p, _, _ in shops]}")


def verify_smart(args, host, logs, seats):
    if args.scenario in {"wait", "replan"}:
        first = match(r"LAB wait (\d+) Human at=(\d+)", host)
        released = match(rf"LAB wait {first[1]} None at=(\d+)", host[first.end():])
        delay = int(released[1]) - int(first[2])
        for log in logs.values():
            match(r"LAB timing status 智能配合 +· +等待真人出牌", log)
        match(r"LAB joint at=\d+ humanPlays=0 actors=\d+ first=PlayCard human=True", host[:first.start()])
        if args.scenario == "wait":
            require(4980 <= delay <= 5500, f"Incorrect smart delay: {delay} ms")
            require("LAB smart " not in host[first.start():first.end()+released.start()], "Submitted during wait")
            match(r"LAB smart \d+ PlayCardAction donorEnded=False", host[first.end()+released.end():])
            # The fixture withholds human input only in round one. Later
            # rounds and completed human plays can legitimately start new waits.
            human = match(r"Player (?:1|1001|1002) playing card ", host)
            quiet = host[:human.start()]
            for seat in seats:
                starts = re.findall(rf"LAB wait {seat} Human at=(\d+)", quiet)
                require(len(starts) == 1, f"Unexpected wait count for {seat} before first human play")
                end = match(rf"LAB wait {seat} None at=(\d+)", quiet)
                require(4980 <= int(end[1]) - int(first[2]) <= 5500, f"Unshared deadline for {seat}")
            match(r"LAB smart \d+ PlayCardAction donorEnded=False", quiet)
        else:
            match(r"LAB human boost FLANKING", next(log for log in logs.values() if "LAB human boost" in log))
            match(r"LAB smart \d+ PlayCardAction donorEnded=False .*flank=True", host[first.end():])
            match(r"LAB joint at=\d+ humanPlays=1 ", host[first.end():])
        print(f"Smart {args.scenario}, observed {delay} ms from waiting to release")
        return
    if args.scenario not in {"boost", "vuln", "combo", "miss", "plain", "priority", "retake"}:
        return
    decisions = re.findall(r"LAB smart (\d+) (\w+) donorEnded=(\w+) pending=(\d+) flank=(\w+) vuln=(\w+)", host)
    require(decisions and decisions[0][1] == "policy", "No first-turn AI decision")
    if args.scenario == "retake":
        cut = match(r"LAB human resumed", host).end()
        boost = match(r"LAB human boost FLANKING", host).start()
        require(cut < boost and "LAB smart " not in host[cut:boost], "Voluntary decision while waiting after a human undo")
        match(r"LAB smart \d+ PlayCardAction donorEnded=True", host[:cut])
        match(r"LAB smart \d+ PlayCardAction donorEnded=False .*flank=True", host[boost:])
        for log in logs.values():
            require(len(re.findall(r"LAB timing status 智能配合 +· +等待真人出牌", log)) >= 2,
                    "Smart wait not visible after human undo")
        return
    if args.scenario == "priority":
        require(int(decisions[0][0]) == seats[1] and decisions[0][3] != "0",
                "The strongest ready provider should lead, breaking ties in seat order")
        require({int(row[0]) for row in decisions} == set(seats), "A provider remained blocked")
    if args.scenario in {"boost", "vuln", "combo", "miss"}:
        for role, log in logs.items():
            match(r"LAB timing status 智能配合 +· +等待真人出牌", log)
        if args.scenario == "miss":
            require(all(row[2] == "True" for row in decisions), "Early action before donor ended without a boost")
        elif args.scenario == "vuln":
            require(decisions[0][5] == "True", "Did not wait for Vulnerable")
        else:
            require(decisions[0][4] == "True", "Did not wait for Flanking")
        if args.scenario == "combo":
            require(decisions[0][5] == "True", "Weaker boost missing in combo fixture")
            match(r"LAB human boost BEAM_CELL", next(log for log in logs.values() if "LAB human boost" in log))
    if args.scenario != "priority":
        for seat in seats:
            rows = [r for r in decisions if int(r[0]) == seat]
            require(rows and rows[0][1] == "policy", f"Missing model decision for {seat}")
            first_play = next((r for r in rows if r[1] == "PlayCardAction"), None)
            require(first_play, f"No first-turn card played by {seat}")
            if args.scenario == "miss":
                require(int(first_play[3]) == args.humans - 1, "Waited for a human with no relevant card")
            else:
                require(first_play[2] == "False", "Waited for donor to end unnecessarily")
    print(f"Smart timing checked {len(decisions)} first-turn decisions/submissions, first={decisions[0]}")


def verify_timing(args, host, logs, journal):
    seats = sorted(int(i) for i in re.findall(r"Controlling \w+ AI=(\d+)\b", host))
    require(len(set(seats)) == args.mates, "Missing controlled AI")
    expected = set({"after": seats, "mixed": seats[:1], "lateSmart": seats[:1], "varied": seats[1:2]}.get(args.timing, []))
    smart = set({"smart": seats, "lateSmart": seats[1:], "varied": seats[:1]}.get(args.timing, []))
    require(set(journal.get("AfterHumans", [])) == expected, "Timing missing from sidecar")
    require(set(journal.get("Smart", [])) == smart, "Smart timing missing from sidecar")
    require(all(n["Kind"] in (2, 3) for n in journal["Records"]), "Transient status leaked into journal")
    require("skipping smart timing" not in host, "Timing failed to read combat state")
    for role, log in logs.items():
        for seat in seats:
            mode = "AfterHumans" if seat in expected else "Smart" if seat in smart else "Immediate"
            match(rf"LAB timing {seat} mode={mode}\b", log)
        if args.scenario == "timing":
            match(r"LAB timing status AI 后打 +· +等待真人结束回合", log)
    verify_smart(args, host, logs, seats)
    if args.scenario == "lateboost":
        potion = match(r"LAB late potion energy=\d+ hand=\d+", host)
        resumed = match(r"Turn 4 resumed player=\d+: 攻击获得增伤", host)
        require(potion.start() < resumed.start() and host.count("Turn 4 resumed") == 1, "Unstable damage recheck")
        match(r"LAB smart \d+ policy donorEnded=False .*vuln=True", host[resumed.end():])
        require(any("撤销结束回合" in n["Text"] and "攻击获得增伤" in n["Text"] for n in journal["Records"]),
                "No damage recheck in journal")
    if args.scenario in {"gift", "energy"}:
        match(r"LAB gift \w+ recipientEnded=True", host)
        match(r"Turn 1 resumed player=\d+", host)
        require(any("撤销结束回合" in note["Text"] for note in journal["Records"]), "Missing successful undo note")
    if args.scenario == "closing":
        match(r"LAB gift BLADE_SYMPHONY recipientEnded=True", host)
        match(r"Turn 2 (play|end)", host)
        require("Turn 1 resumed" not in host and "UndoEndPlayerTurnAction" not in host, "Reopened a closed turn")
        require(not any("撤销结束回合" in n["Text"] for n in journal["Records"]), "False undo in combat history")
    if args.scenario == "tutor":
        match(r"LAB gift TUTOR recipientEnded=False", host)
        choice = match(r"Choice \d+ FromCombatPile", host)
        first = match(r"LAB gate \d+ pending=\d+ policy", host)
        require(choice.start() < first.start(), "Required choice did not resolve before voluntary play")
        if args.timing == "smart":
            wait = match(r"LAB timing status 智能配合 +· +等待真人出牌", host)
            require(wait.start() < choice.start(), "Smart timing wasn't waiting during mandatory choice")
        else:
            require(not re.search(r"LAB gate \d+ pending=[1-3]", host), "Acted while donor pending")
    if args.scenario == "relay":
        recipient = seats[1]
        match(rf"LAB ally energy target={recipient}\b", host)
        match(rf"Turn 1 resumed player={recipient}\b", host)
        require(any(n["Id"] == recipient and "撤销结束回合" in n["Text"] for n in journal["Records"]),
                "AI-to-AI support did not reopen the correct seat")
    if args.scenario != "timing":
        return
    match(r"LAB human resumed", host)
    actions = re.findall(r"LAB gate (\d+) pending=(\d+) (\w+)", host)
    for seat in set(seats):
        rows = [(int(n), action) for i, n, action in actions if int(i) == seat]
        require(any(a == "PlayCardAction" for _, a in rows), f"Seat {seat} never played")
        if seat in expected:
            require(all(n == 0 for n, _ in rows), f"Seat {seat} acted before the last human")
            require(any(a == "policy" for _, a in rows) or args.fallback, f"No policy calls for {seat}")
        else:
            require(any(n > 0 and a == "PlayCardAction" for n, a in rows), f"Early seat {seat} did not act early")
    print(f"Verified human undo, {len(actions)} decision/submission checks, {len(expected)} late AI")


def check(args):
    logs = {p.stem: p.read_text("utf-8", errors="replace") for p in args.logs.glob("*.log")}
    require(len(logs) == args.humans, "Missing game log")
    host = next(log for role, log in logs.items() if not role.startswith("client"))
    if args.scenario == "leave-rewards":
        require(args.floors >= 4, "Use -Floors 4 to leave the boss on floor 3")
        vote = ("LAB proceeding in Blitz with rewards still open" if args.blitz
                else "LAB voting with rewards still open")
        ready = "LAB ready for next act after floor 3 with rewards still open"
        for log in logs.values():
            vote_end = match(vote, log).end()
            match(ready, log[vote_end:])

        after_vote = host.split(vote, 1)[1]
        regular, boss = after_vote.split(ready, 1)
        card = "[SpireTeam] Reward CardReward"
        require(regular.count(card) >= args.mates, "Missing AI card rewards after the map vote")
        require(boss.count(card) >= args.mates, "Missing AI card rewards after next-act readiness")
    if args.scenario == "foul":
        def shop_state(log):
            return sorted(re.findall(r"LAB foul exit (\d+) gold=(\d+) foul=0 relics=(\w+,\w+)", log))
        expected = shop_state(host)
        require(len(expected) == args.mates and all(int(gold) < 200 for _, gold, _ in expected),
                "Expected a relic bought with Foul Potion proceeds for each AI")
        for role, log in logs.items():
            require(shop_state(log) == expected, f"{role} shop state differs before exit")
    observed = set()
    for role, log in logs.items():
        if args.build:
            version = json.loads((Path(__file__).resolve().parents[1] / "SpireTeam.json").read_text("utf-8"))["version"]
            loaded = re.findall(r"\[SpireTeam\] Loaded ([^\r\n]+)", log)
            require(loaded == [f"{version}.0 for {args.build} (SpireTeam)"],
                    f"{role} wrong or duplicate mod initialization: {loaded}")
        if role.startswith("client"):
            require("[SpireTeam] Controlling " not in log, f"{role} took control of an AI seat")
            require("SpireNet ready" not in log, f"{role} loaded a policy")
        errors = re.findall(r"^.*(?:\[ERROR\]|\w+Exception:|Unidentified prompt|[Cc]hecksum mismatch|[Dd]ivergence detected|[Dd]esync detected).*", log, re.M)
        require(not errors, f"{role} errors: {errors[:2]}")
        goal = str(args.floors)
        if args.scenario == "journey":
            goal = match(r"LAB VICTORY reached final room after (\d+) floors, act=2", log)[1]
        final = match(rf"LAB PASS {role} {goal} (seats={args.mates + args.humans} [^\r\n]+)", log)
        if args.human:
            require(final[1].startswith(f"seats={args.mates + args.humans} {args.human} hp="),
                    f"{role} wrong human character")
        records = match(r"LAB log (\d+) digest=(\w+) names=([^\r\n]+)", log)
        require(len(records[3].split(",")) == args.mates, f"{role} lost AI seats")
        observed.add((final[1], records.groups()))
        if args.scenario == "fool":
            match(r"LAB Fool status 可用箭矢 \d+ / [1-9]\d* +· +旋律 [1-3] / 3", log)
        if args.scenario == "rooms" and args.floors >= 6:
            for page in range(4):
                require(f"LAB page {page} bounds=" in log, f"{role} missing viewer page {page}")
            require("LAB review completed" in log, f"{role} could not review battle actions")
    require(len(observed) == 1, "Clients disagree on end state or journal")
    if args.bot:
        count = 6 if args.build == "v0.115.0" else 5
        seats = re.findall(rf"LAB seat (\d+) name=\S+ role=(\w+) choices={count}\b", host)
        require(len(seats) == args.mates and seats[0][1] == args.bot, "Wrong AI roster or character menu")
        for seat, character in seats:
            match(rf"Controlling {character} AI={seat}\b", host)
    if args.humans > 1 and "load" not in logs:
        require("LAB bound loopback" in host, "Loopback binding not confirmed")
    if args.scenario == "recovery":
        _, paused, after_pause = host.partition("LAB paused")
        hold, resumed, after_resume = after_pause.partition("LAB resumed")
        require(paused and resumed, "Missing pause or resume")
        require(not re.search(r"\[SpireTeam\] Turn \d+ ", hold), "AI acted during pause")
        retries = re.findall(r"SpireNet retry (\d+) for Combat", after_resume)
        require(retries == ["1", "2", "3"], "Expected three combat retries")
        _, timeout, recovered = after_resume.partition("Using fallback: Policy response timeout")
        require(timeout and host.count("Using fallback:") == 1, "Expected exactly one timeout fallback")
        match(r"SpireNet (?:PlayCard|EndTurn|UsePotion|DiscardPotion)\(seat ", recovered)
        for role, log in logs.items():
            if role.startswith("client"):
                require("LAB guest observed pause" in log, "Pause not visible to guest")
    elif args.fallback:
        require("Using fallback:" in host, "Fallback was not exercised")
    else:
        require("Using fallback:" not in host, "Unexpected inference error")
    sidecar = list((args.logs / "profile-1").glob("**/SpireTeam/history/*.json"))
    require(len(sidecar) == 1, "Missing history snapshot")
    journal = json.loads(sidecar[0].read_text("utf-8-sig"))
    if not args.fallback and args.floors >= 3 and not args.resume and args.scenario not in {"shortage", "empty", "split"}:
        require("SpireNet ready" in host, "Expected at least one policy evaluation")
    if args.timing:
        verify_timing(args, host, logs, journal)
    entries = journal["Records"]
    count, checksum, names = next(iter(observed))[1]
    require(len(entries) == int(count) and digest(entries) == checksum, "History incomplete at vanilla checkpoint")
    if args.scenario in {"rolls", "early", "shortage", "empty", "rounds"}:
        verify_chests(args, host, logs, entries)
    # The reward fixture goes straight from a regular fight to the boss, without a shop.
    if args.blitz and not args.resume and args.scenario != "leave-rewards":
        verify_blitz(host)
    if args.scenario == "split":
        verify_split(args, host, logs)
    if args.scenario == "eventcompat":
        verify_events(args, host, logs, entries)
    if "load" in logs:
        initial = match(r"LAB ready to load \d+ history=(\d+) digest=(\w+)", host)
        require(digest(entries[:int(initial[1])]) == initial[2], "Earlier journal was lost during resume")
        if args.resume:
            old = list((args.resume / "profile-1").glob("**/SpireTeam/history/*.json"))
            require(len(old) == 1, "Missing original save history")
            before = json.loads(old[0].read_text("utf-8-sig"))
            require(journal.get("Picks", {}) == before.get("Picks", {}), "AI pick rules changed on resume")
            require(journal["Names"] == before["Names"] and
                    set(journal.get("AfterHumans", [])) == set(before.get("AfterHumans", [])) and
                    set(journal.get("Smart", [])) == set(before.get("Smart", [])),
                    "AI names or timing changed during resume")
            require(len(before["Records"]) == int(initial[1]) and
                    entries[:len(before["Records"])] == before["Records"], "Stored journal did not survive load")
    if args.scenario == "removal":
        for text in ("商店  移除卡牌", "选择移除", "移除卡牌  "):
            require(sum(n["Text"].startswith(text) for n in entries) == args.mates, "Missing removal journal entry")
    if args.scenario == "delayed":
        require("LAB early map request" in host, "Did not exercise early map input")
        require("LAB rewards before departure" in host, "AI did not finish rewards before leaving")
    if args.scenario == "ally":
        require("LAB ally energy target=" in host, "No multiplayer card played")
    if args.scenario == "fool":
        match(r"Turn \d+ play (WAH_|KI_|CHO_)", host)
    print(f"Verified {args.scenario}, {len(logs)} game process(es), {args.mates} AI, {count} journal records, digest {checksum}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("logs", type=Path)
    parser.add_argument("scenario")
    parser.add_argument("humans", type=int)
    parser.add_argument("mates", type=int)
    parser.add_argument("floors", type=int)
    parser.add_argument("--fallback", action="store_true")
    parser.add_argument("--human")
    parser.add_argument("--blitz", action="store_true")
    parser.add_argument("--bot")
    parser.add_argument("--timing", choices=["now", "after", "mixed", "smart", "varied", "lateSmart"])
    parser.add_argument("--resume", type=Path)
    parser.add_argument("--build")
    check(parser.parse_args())
