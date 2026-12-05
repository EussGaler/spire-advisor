"""Opt-in real-checkpoint smoke checks; synthetic observations, no game or network peers required.

Run with --models-dir <six checkpoints> --vocab-dir <vocab>. This checks input/output
compatibility and local-seat model switching, not recommendation quality or live networking.
"""
from __future__ import annotations

import argparse
import json
import math
import struct
from pathlib import Path

from test_server import _i32, _pack_obs_frame
from infer import AdvisorEngine, discover_character_ckpts
from spire import schema as S
from spire.proto import fnv1a32, parse_frame


def observation(model, character: str, count: int, seat: int, combat: bool, overrides=None) -> bytes:
    vocab = model.vocab
    other = "IRONCLAD" if character != "IRONCLAD" else "SILENT"
    chars = [vocab.id("character", character if s == seat else other) for s in range(count)]
    card = next(i for i, name in enumerate(vocab.categories["card"].entries) if "STRIKE" in name)
    actions = ([(int(S.Verb.PLAY_CARD), 0, int(S.Table.CARDS)), (int(S.Verb.END_TURN), 0)]
               if combat else [(int(S.Verb.TRAVEL), 0), (int(S.Verb.TRAVEL), 1)])
    kwargs = dict(
        vocab_hash=vocab.hash, catalog_hash=model.catalog.hash,
        kind=int(S.Kind.COMBAT if combat else S.Kind.MAP), in_combat=combat,
        actions=actions, map_nodes=2,
        seats=[(s, cid, 0) for s, cid in enumerate(chars)],
        creatures=[(s, 1, 60, 0) for s in range(count)] + ([(-1, 1, 40, 0)] if combat else []),
        cards=[(int(S.Zone.HAND), 0, 1, card, 0)] if combat else [],
        include_forecast=True, include_calc=True, include_struct_ref=True,
        include_public_v2=True, include_calc5=True, include_calc6=True,
    )
    extra = dict(overrides or {})
    target = extra.pop("target", count)
    globals_extra = extra.pop("globals", {})
    kwargs.update(extra)
    actions = kwargs["actions"]
    payload = bytearray(_pack_obs_frame(**kwargs))
    frame = parse_frame(payload)
    def cell(table, row, column, value):
        offset = (frame.offsets[int(table)] + row * S.N_COLS[int(table)] + int(column)) * S.WORD
        struct.pack_into("<i", payload, offset, value)

    for field, value in ((S.G.ACTING_SEAT, seat), (S.G.VIEW_MODE, 1), (S.G.VIEW_SEAT, seat)):
        struct.pack_into("<i", payload, S.GLOBAL_OFFSET + int(field) * S.WORD, value)
    for field, value in globals_extra.items():
        struct.pack_into("<i", payload, S.GLOBAL_OFFSET + int(field) * S.WORD, value)
    for row in range(len(actions)):
        cell(S.Table.ACTIONS, row, S.ActionCol.SEAT, seat)
    for s in range(count):
        for column, value in ((S.SeatCol.CREATURE_ROW, s), (S.SeatCol.ALIVE, 1),
                              (S.SeatCol.HP, 60), (S.SeatCol.MAX_HP, 60),
                              (S.SeatCol.PRIVATE_VISIBLE, int(s == seat))):
            cell(S.Table.SEATS, s, column, value)
    for row in range(len(frame.table(S.Table.OPTIONS))):
        cell(S.Table.OPTIONS, row, S.OptionCol.SEAT, seat)
    for row in range(len(frame.table(S.Table.CARDS))):
        cell(S.Table.CARDS, row, S.CardCol.SEAT, seat)
    if combat and frame.n_actions and actions[0][0] == int(S.Verb.PLAY_CARD):
        cell(S.Table.ACTIONS, 0, S.ActionCol.TGT_ROW, target)
    for tid in range(S.N_TABLES):
        struct.pack_into("<i", payload, S.DIR_OFFSET + (tid * S.DIR_STRIDE + 4) * S.WORD,
                         _i32(fnv1a32(frame.table_bytes(tid))))
    parse_frame(payload, verify_hashes=True)
    return bytes(payload)


def special_observations(catalog, vocab, character):
    """Every catalog MP/ally card, all Ancient relics (including Neow), shared event pages and chest phases."""
    for raw_id, levels in catalog["categories"]["card"].items():
        rec = levels[0]
        if rec.get("character") not in (None, character):
            continue
        if rec.get("multiplayer_constraint") != "MultiplayerOnly" and rec.get("target_type") not in ("AnyAlly", "AllAllies"):
            continue
        for count in (2, 4):
            target_type = rec.get("target_type")
            target = 0 if target_type == "AnyAlly" else count if target_type == "AnyEnemy" else -1
            yield "mp-card", count, True, {
                "cards": [(int(S.Zone.HAND), 0, 1, int(raw_id), 0)], "target": target,
            }

    ancient = [int(i) for i, rec in catalog["categories"]["relic"].items() if rec["rarity"] == "Ancient"]
    assert len(ancient) >= 100, "Expected the game's Ancient/Neow relic catalog"
    yield "ancient-owned", 4, True, {
        "relics": [(int(S.ItemZone.OWNED), i % 4, rid, 0) for i, rid in enumerate(ancient)],
    }
    neow = vocab.id("event", "NEOW")
    # Ancient buttons are generated dynamically; this catalog intentionally has no fixed Neow option keys.
    # Exercise the same <UNK> key fallback used by the live encoder, retaining the explicit relic references.
    neow_keys = catalog["categories"]["event"][str(neow)]["option_keys"] or ["<UNK>"]
    for start in range(0, len(ancient), 3):
        ids = ancient[start:start + 3]
        options = [(int(S.OptionKind.EVENT_OPTION), i,
                    vocab.id("event_option_key", neow_keys[i % len(neow_keys)]), 0, int(S.Table.RELICS), i)
                   for i in range(len(ids))]
        yield "ancient-offer", 4, False, {
            "kind": int(S.Kind.EVENT), "event_id": neow,
            "globals": {S.G.ANCIENT_EVENT: neow, S.G.EVENT_FLAGS: int(S.EventFlag.ANCIENT)},
            "relics": [(int(S.ItemZone.OFFER), 3, rid, 0) for rid in ids], "options": options,
            "actions": [(int(S.Verb.CHOOSE_OPTION), i, int(S.Table.OPTIONS)) for i in range(len(ids))],
        }

    for event_id, rec in catalog["categories"]["event"].items():
        event_name = vocab.name("event", int(event_id))
        if not (rec.get("is_shared") or rec.get("is_ancient")):
            continue
        if event_name in ("FAKE_MERCHANT", "WAR_HISTORIAN_REPY", "DEPRECATED_ANCIENT_EVENT"):
            continue
        keys = rec["option_keys"][:2] or ["<UNK>", "<UNK>"]
        for voted in (False, True):
            flags = int(S.EventFlag.SHARED) if rec.get("is_shared") else int(S.EventFlag.ANCIENT)
            options = [(int(S.OptionKind.EVENT_OPTION), i, vocab.id("event_option_key", key),
                        int(S.OptionFlag.VOTE_SEAT0 | S.OptionFlag.VOTE_SEAT1) if voted and i == 0 else 0,
                        -1, -1) for i, key in enumerate(keys)]
            yield "event-votes", 4, False, {
                "kind": int(S.Kind.EVENT), "event_id": int(event_id), "options": options,
                "globals": {S.G.EVENT_FLAGS: flags},
                "actions": [(int(S.Verb.CHOOSE_OPTION), i, int(S.Table.OPTIONS)) for i in range(len(keys))],
            }

    for count in (2, 3, 4):
        relics = [(int(S.ItemZone.OFFER), count - 1, ancient[i], 0) for i in range(count)]
        options = [(int(S.OptionKind.TREASURE_RELIC), i, 0,
                    int(S.OptionFlag.VOTE_SEAT0 | S.OptionFlag.VOTE_SEAT1) if i == 0 else 0,
                    int(S.Table.RELICS), i) for i in range(count)]
        for phase in ("open", "vote", "awarded", "empty"):
            owned = [(int(S.ItemZone.OWNED), i, ancient[i], 0) for i in range(count)]
            yield "treasure-" + phase, count, False, {
                "kind": int(S.Kind.TREASURE), "kind_sub": 0 if phase == "open" else 1,
                "relics": relics if phase == "vote" else owned if phase == "awarded" else [],
                "options": options if phase == "vote" else [],
                "actions": ([(int(S.Verb.CHOOSE_OPTION), i, int(S.Table.OPTIONS)) for i in range(count)]
                            if phase == "vote" else [(int(S.Verb.OPEN_CHEST if phase == "open" else S.Verb.PROCEED), 0)]),
            }


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--models-dir", type=Path, required=True)
    parser.add_argument("--vocab-dir", type=Path, required=True)
    args = parser.parse_args()
    catalog = json.loads((args.vocab_dir / "catalog.json").read_text(encoding="utf-8"))
    models = discover_character_ckpts(args.models_dir)
    expected = {"DEFECT", "FOOL", "IRONCLAD", "NECROBINDER", "REGENT", "SILENT"}
    assert set(models) == expected, f"Expected all six roles, found {set(models)}"
    engine = AdvisorEngine(next(iter(models.values())), device="cpu", vocab_dir=args.vocab_dir,
                           char_ckpts=models, models_dir=args.models_dir, allow_auto_switch=True)
    cases = 0
    special_counts = {}
    for character in sorted(models):
        for count in (2, 3, 4):
            for seat in range(count):
                for combat in (False, True):
                    cases += 1
                    frame = observation(engine.model, character, count, seat, combat)
                    reply = engine.infer(req_id=cases, game=f"mp-smoke-{cases}", frame_bytes=frame, peek=True)
                    assert reply["ok"], reply
                    assert reply["model_character"] == reply["frame_character"] == character, reply
                    assert not reply["character_mismatch"], reply
                    assert math.isfinite(reply["pwin"]) and 0 <= reply["pwin"] <= 1, reply
                    assert len(reply["actions"]) == 2, reply
                    assert {a["row"] for a in reply["actions"]} == {0, 1}, reply
                    assert all(math.isfinite(a["prob"]) for a in reply["actions"]), reply
        print(f"PASS: {character}: map/combat, 2/3/4 players, every local seat", flush=True)
        for label, count, combat, kwargs in special_observations(catalog, engine.model.vocab, character):
            cases += 1
            payload = observation(engine.model, character, count, count - 1, combat, kwargs)
            frame = parse_frame(payload)
            reply = engine.infer(req_id=cases, game=f"mp-special-{cases}", frame_bytes=payload, peek=True)
            assert reply["ok"] and reply["model_character"] == character, (label, reply)
            assert math.isfinite(reply["pwin"]) and 0 <= reply["pwin"] <= 1, (label, reply)
            assert len(reply["actions"]) == frame.n_actions, (label, reply)
            assert {a["row"] for a in reply["actions"]} == set(range(frame.n_actions)), (label, reply)
            assert all(math.isfinite(a["prob"]) for a in reply["actions"]), (label, reply)
            special_counts[label] = special_counts.get(label, 0) + 1
        print(f"PASS: {character}: multiplayer cards, Ancient/Neow relics, shared events and treasure phases", flush=True)
    print(f"PASS: {cases} real-checkpoint multiplayer inference cases", flush=True)
    print("Special cases: " + json.dumps(special_counts, sort_keys=True), flush=True)


if __name__ == "__main__":
    main()
