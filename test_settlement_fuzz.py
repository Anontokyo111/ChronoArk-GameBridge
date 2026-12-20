"""Deterministic in-memory receipt mutations. No game, HTTP, journal or fixture files."""
from copy import deepcopy
from dataclasses import replace
import random
import unittest

from bridge_control.outcomes import ClassifiedResult, ResultClassification as Kind
from bridge_control.reconciliation import CommandOutcomeEvidence, ReconciliationReport
from bridge_control.requests import PendingUnknownCommand
from bridge_control.results import (classify_command_result, classify_recorded_command_result,
                                    is_later_outside_defeat_snapshot)
from draw_results import (PURCHASE, SELECT, draw_fields, draw_purchase_is_current,
                          payload_binding, selection_matches_purchase)
from governance import GovernanceGate
from test_draw_lifecycle import _live_purchase, _payload, _response

SEED = 0x6A25518
INT_MAX = 2**31 - 1
LONG_MAX = 2**63 - 1
MISSING = object()
BAD = (MISSING, None, [], {}, True, False, 1, 0, 1.0, "1", "", -1, LONG_MAX + 1)
FP = "f" * 64
APPLIED = "CONFIRMED_APPLIED"


def mp():
    return dict(targetScope="current_run_party", evidenceSource="same_dispatch_native",
                before=dict(soulstones=5, upgradeCount=1, effectiveAp=4),
                after=dict(soulstones=3, upgradeCount=2, effectiveAp=5),
                expectedCost=2, outcome=APPLIED, reason="EXACT_NATIVE_DELTA")


def receipt(command, kind, phase=None, *, battle=False, modal=None):
    state = dict(sequence=13, sessionId="s2-test", stateHash="after")
    body = dict(commandType=command, commandId="cmd", requestFingerprint=FP,
                status="SUCCEEDED", ok=True, errorCode=None, executionStage="COMPLETED",
                verification=dict(evidenceType=kind, lifecyclePhase=phase, accepted=True,
                                  executed=True, effectObserved=True, beforeSequence=10,
                                  afterSequence=13, beforeStateHash="before", afterStateHash="after"))
    if battle:
        body["snapshot"] = dict(state=dict(state, battleId="b"))
    else:
        body["worldSnapshot"] = state
    if modal:
        body.update(status="SUCCEEDED_AWAITING_MODAL_CHOICE", modalType=modal)
    return body


def cases():
    for command, kind in (("play_card", "PLAY_CARD_REMOVED"), ("use_fixed_ability", "FIXED_ABILITY_USED"),
                          ("use_battle_item", "BATTLE_POTION_USED"), ("end_turn", "TURN_ADVANCED"),
                          ("wait_turn", "WAIT_TURN_USED"), ("select_modal_skill", "MODAL_CHOICE_VERIFIED"),
                          ("exchange_card", "EXCHANGE_CARD_VERIFIED")):
        yield receipt(command, kind, battle=True)
    turn = receipt("end_turn", "END_TURN_MODAL_CHOICE_READY", battle=True, modal="SelectSkillList")
    turn["snapshot"]["state"].update(inBattle=True, battleEnded=False)
    turn["snapshot"].update(actionReadiness=dict(ready=False, reason="MODAL_SKILL_SELECT_OPEN"),
                            modalSelection=dict(modalSessionId="new", modalRevision=1, optionsComplete=True,
                                                modalType="SelectSkillList", unreadableOptionCount=0,
                                                options=[dict(interactable=True, optionId="1")]))
    yield turn
    wave = receipt("play_card", "FIRST_WAVE_ACTION_OBSERVED", battle=True)
    wave["snapshot"]["state"].update(battleWave=1, waveRewardReady=True, battleEnded=True, inBattle=False)
    yield wave
    defeat = receipt("end_turn", "BATTLE_DEFEAT_SETTLED", "BATTLE_TERMINAL", battle=True)
    defeat["verification"]["battleTerminal"] = dict(
        commandId="cmd", requestFingerprint=FP, sessionId="s2-test", sourceBattleId="b", sourceTurn=1,
        triggerSeq=11, terminalSeq=12, actionEvidenceType="TURN_END_ENTERED_ENEMY_TURN",
        nativeEndType=1, outcome="DEFEAT_GAME_OVER")
    yield defeat
    yield receipt("camp_next_stage", "CAMP_NEXT_STAGE_ENTERED", "CAMP_NEXT_STAGE_ENTERED")
    yield receipt("store_buy_item", "STORE_BUY_DELIVERY", "STORE_BUY_CONFIRMED")
    for evidence in ("EQUIP_ASYNC_CONFIRMED", "EQUIP_CONSERVATION_FASTPATH"):
        yield receipt("equip_inventory_item", evidence, "EQUIP_EFFECT_CONFIRMED")
    yield receipt("reward_claim_all", "REWARD_CLAIM_VERIFIED", "REWARD_CLAIM_CONFIRMED")
    yield receipt("char_stat_level_up", "UPGRADE_MODAL_ATTRIBUTED", "UPGRADE_READY", modal="SelectSkillList")
    for kind, fact in (("UI_CANCELLED", "ui_closed:UI_Camp"),
                       ("PASSIVE_UNLOCK_DISMISSED", "ui_closed:PassiveUnlock")):
        cancel = receipt("world_cancel_ui", kind, kind)
        cancel["verification"].update(riskTier="REVERSIBLE", retryPolicy="REOBSERVE_AND_DECIDE", provenFacts=[fact])
        cancel["worldSnapshot"].update(sceneMode="camp")
        yield cancel
    reward = "REWARD_PARTIAL_INVENTORY_FULL"
    full = receipt("reward_claim_all", reward, reward)
    full["worldSnapshot"].update(sceneMode="reward", inventoryFreeSlots=0, rewardDetail=dict(itemCount=1))
    full["verification"].update(riskTier="IRREVERSIBLE", retryPolicy="DO_NOT_RETRY_SAME_INTENT",
                                provenFacts=[reward, "inventory_free_slots:0", "remaining:keyx2",
                                             "gold_gain:1", "soul_gain:0", "time_money_gain:0"])
    yield full
    gift = receipt("gift_item_confirm", "GIFT_ITEMS_CLAIMED", "GIFT_CLAIM_SETTLED")
    gift["verification"].update(riskTier="IRREVERSIBLE", retryPolicy="DO_NOT_RETRY_SAME_INTENT",
                                giftClaim=dict(modalSessionId="gift", expectedCount=1, creditedCount=1,
                                               exactDeltaMatched=True, windowClosed=True))
    yield gift
    end = receipt("endgame_ending_choose", "ENDING_CHOICE_RUN_RESULT", "ENDING_CHOICE_RUN_RESULT")
    end["worldSnapshot"].update(sceneMode="run_result", runResult=dict(endingType="Normal", outcome="victory"))
    yield end
    upgrade = receipt("char_stat_upgrade_mp", "PARTY_MP_NATIVE_STATE", "PARTY_MP_CHECKED")
    upgrade["verification"]["partyMp"] = mp()
    yield upgrade
    for purchase in (True, False):
        draw = _response(purchase)
        draw["verification"].update(beforeStateHash="before", afterSequence=13, afterStateHash="after")
        world = _live_purchase() if purchase else dict(sceneMode="char_stat", sessionId="s2-test")
        draw["worldSnapshot"] = dict(world, sequence=13, stateHash="after")
        yield draw

    wait_loss = deepcopy(defeat)
    wait_loss["commandType"] = "wait_turn"
    wait_loss["verification"]["battleTerminal"]["actionEvidenceType"] = "WAIT_TURN_USED"
    yield wait_loss
    for kind, surface in (("WAIT_TURN_USED", None), ("STAGE_BOSS_VICTORY_HANDOFF", "dialogue")):
        win = receipt("wait_turn", kind, battle=True)
        win["snapshot"]["state"].update(inBattle=False, battleEnded=True,
                                        victoryRewardReady=surface is None, stageBossVictorySurface=surface)
        win["verification"]["diffSummary"] = "WAIT_TURN_USED nativeVictory=True surface=" + (surface or "")
        yield win


def context(body):
    battle = "b" if "snapshot" in body else None
    command = body["commandType"]
    binding = payload_binding(SELECT, _payload(body)) if command == SELECT else None
    return PendingUnknownCommand(body["commandId"], battle, 1, "timeout", command,
                                 draw_binding=binding, draw_purchase_id="buy" if binding else None,
                                 request_fingerprint=FP, session_id="s2-test", modal_session_id="gift",
                                 submitted_state_version=f"{battle or 'world'}:10:before")


def live(body, p, status=200):
    return classify_command_result(body, p.command_id, status, expected_command_type=p.command_type,
                                   expected_fingerprint=p.request_fingerprint, expected_session_id=p.session_id,
                                   expected_battle_id=p.expected_battle_id, expected_modal=p.modal_session_id,
                                   submitted_state_version=p.submitted_state_version,
                                   expected_draw_binding=p.draw_binding, expected_draw_purchase_id=p.draw_purchase_id)


def mutate(body, path, value):
    obj = result = deepcopy(body)
    for key in path[:-1]:
        obj = obj[key]
    if value is MISSING:
        del obj[path[-1]]
    else:
        obj[path[-1]] = value
    return result


def paths(obj, prefix=()):
    if isinstance(obj, (dict, list)):
        for key, value in (obj.items() if isinstance(obj, dict) else enumerate(obj)):
            yield prefix + (key,)
            yield from paths(value, prefix + (key,))


class ReceiptFuzzTests(unittest.TestCase):
    def test_field_victory_requires_native_command_witness(self):
        master = "PROGRAM_MASTER_BATTLE_VICTORY"
        boss = "STAGE_BOSS_VICTORY_HANDOFF"
        witnesses = dict(play_card="BOUND_SKILL_USED", use_fixed_ability="BOUND_SKILL_USED",
                         wait_turn="WAIT_TURN_USED", end_turn="TURN_END_ENTERED_ENEMY_TURN",
                         use_battle_item="BOUND_ITEM_CONSUMED")
        examples = [(master, cmd, "win actionWitness=" + witness) for cmd, witness in witnesses.items()]
        examples += [(boss, "wait_turn", "WAIT_TURN_USED nativeVictory=True surface=field"),
                     (boss, "end_turn", "end_turn stage_boss_victory surface=field"),
                     (boss, "play_card", "Bound card skill executed. stage_boss_victory surface=field"),
                     (boss, "use_fixed_ability", "use_fixed_ability nativeWitness=BOUND_SKILL_USED "
                                                "nativeVictory=True stage_boss_victory surface=field"),
                     (boss, "use_battle_item", "battle_item_consumed source=inventory slot=0 "
                                              "key=potion stage_boss_victory surface=field")]
        for kind, cmd, summary in examples:
            body = receipt(cmd, kind, battle=True)
            body["verification"]["diffSummary"] = summary
            state = body["snapshot"]["state"]
            state.update(inBattle=False, battleEnded=kind == boss, battleId=None, stageBossVictorySurface="field")
            p = context(body)
            with self.subTest(kind=kind, command=cmd):
                self.assertEqual(self.pair(body, p), Kind.TERMINAL_OK)
                for key, bad in (("battleId", "foreign"), ("battleId", MISSING), ("sessionId", "foreign"),
                                 ("inBattle", True), ("battleEnded", 0), ("stageBossVictorySurface", "dialogue"),
                                 ("stageBossVictorySurface", MISSING), ("sequence", 10)):
                    self.assertEqual(self.pair(mutate(body, ("snapshot", "state", key), bad), p), Kind.UNKNOWN)
                for key, bad in (("diffSummary", MISSING), ("diffSummary", "win actionWitness=OTHER"),
                                 ("accepted", False), ("beforeStateHash", "bad"), ("afterSequence", 9)):
                    self.assertEqual(self.pair(mutate(body, ("verification", key), bad), p), Kind.UNKNOWN)
                for bad in (dict(requestFingerprint="foreign"), dict(commandId="alien"), dict(commandType="other")):
                    self.assertEqual(self.pair(dict(body, **bad), p), Kind.UNKNOWN)

    def test_anvil_relic_claim_paths_and_special_only_delivery(self):
        kind = "ANVIL_RELIC_DELIVERED"
        for command in ("reward_claim_item", "reward_claim_all"):
            body = receipt(command, kind, kind)
            body["verification"].update(riskTier="IRREVERSIBLE", retryPolicy="DO_NOT_RETRY_SAME_INTENT",
                                        provenFacts=["exact_selected_relic_delivered", "reward_slot_cleared"])
            p = context(body)
            self.assertEqual(self.pair(body, p), Kind.TERMINAL_OK)
            for key, bad in (("riskTier", "REVERSIBLE"), ("retryPolicy", "SAFE_TO_RETRY"),
                             ("provenFacts", ["reward_slot_cleared"]), ("provenFacts", ["generic"]),
                             ("beforeSequence", 14), ("lifecyclePhase", "REWARD_CLAIM_CONFIRMED")):
                self.assertEqual(self.pair(mutate(body, ("verification", key), bad), p), Kind.UNKNOWN)
        partial = next(b for b in cases() if b["verification"]["evidenceType"] == "REWARD_PARTIAL_INVENTORY_FULL")
        facts = partial["verification"]["provenFacts"]
        facts[facts.index("gold_gain:1")] = "gold_gain:0"
        p = context(partial)
        self.assertEqual(self.pair(partial, p), Kind.UNKNOWN)
        for value in ("1", str(INT_MAX), "0", "-1", "+1", "1.0", "１", "", str(INT_MAX + 1), "9"*100):
            fact = "special_rewards_delivered:" + value
            with self.subTest(value=value):
                path = ("verification", "provenFacts")
                self.assertEqual(self.pair(mutate(partial, path, facts + [fact]), p),
                                 Kind.TERMINAL_OK if value in ("1", str(INT_MAX)) else Kind.UNKNOWN)
                for extra in ("special_rewards_delivered:2", "unknown:1", "gold_gain:1", "inventory_free_slots:0"):
                    self.assertEqual(self.pair(mutate(partial, path, facts + [fact, extra]), p), Kind.UNKNOWN)

    def test_wait_terminal_witnesses_live_and_history(self):
        for body in cases():
            if body["commandType"] != "wait_turn":
                continue
            v = body["verification"]
            if "battleTerminal" in v:
                fields = [(("verification", "battleTerminal", k), bad) for k, bad in (
                    ("sourceBattleId", "foreign"), ("sessionId", "foreign"), ("requestFingerprint", "wrong"),
                    ("actionEvidenceType", MISSING), ("actionEvidenceType", "BOUND_SKILL_USED"))]
                fields.append((("snapshot", "state", "victoryRewardReady"), True))
            elif "diffSummary" in v:
                fields = [(("verification", "diffSummary"), MISSING), (("snapshot", "state", "inBattle"), True),
                          (("snapshot", "state", "battleEnded"), False)]
            else:
                continue
            for path, value in fields + [(("snapshot", "state", "battleId"), "foreign"),
                                         (("status",), "FAILED"), (("status",), "SUCCEEDED_AWAITING_MODAL_CHOICE")]:
                with self.subTest(kind=v["evidenceType"], path=path, value=value):
                    bad = mutate(body, path, value)
                    self.assertEqual(self.pair(bad, context(body)), Kind.UNKNOWN)
                    self.assertEqual(live(bad, context(body)).reason, "INVALID_SETTLEMENT_RECEIPT")

    def test_phoenix_live_and_history_stop(self):
        for command in ("play_card", "use_fixed_ability"):
            body = receipt(command, "PHOENIX_DONT_ACT", battle=True)
            body.update(status="FAILED", ok=False, errorCode="PHOENIX_DONT_ACT",
                        retryable=False, retryRequiresNewCommandId=False)
            body["verification"]["effectObserved"] = False
            p = context(body)
            self.assertEqual(self.pair(body, p, 409), Kind.SAFE_STOP)
            self.assertEqual(classify_recorded_command_result(body, 200, p).kind, Kind.SAFE_STOP)
            for key, value in (("status", "SUCCEEDED"), ("ok", True), ("retryable", True),
                               ("executionStage", "VALIDATING"), ("requestFingerprint", "foreign")):
                self.assertEqual(self.pair(dict(body, **{key: value}), p, 409), Kind.UNKNOWN)
            for key in ("effectObserved", "accepted", "executed", "evidenceType"):
                self.assertEqual(self.pair(mutate(body, ("verification", key), MISSING), p, 409), Kind.UNKNOWN)

    def pair(self, body, pending, status=200):
        result = live(body, pending, status)
        self.assertEqual(result.kind, classify_recorded_command_result(body, status, pending).kind)
        return result.kind

    def test_valid_controls_and_status_contracts(self):
        for body in cases():
            p = context(body)
            with self.subTest(command=p.command_type, evidence=body["verification"]["evidenceType"]):
                expected = Kind.DRAW_SELECTION_PENDING if p.command_type == PURCHASE else Kind.TERMINAL_OK
                self.assertEqual(self.pair(body, p), expected)
                for status in ("REJECTED", "FAILED", "OUTCOME_UNKNOWN", "PARTIAL", "timeout",
                               "SUCCEEDED" if body["status"] != "SUCCEEDED" else "SUCCEEDED_AWAITING_MODAL_CHOICE"):
                    self.assertNotIn(self.pair(dict(body, status=status), p), (Kind.TERMINAL_OK, Kind.DRAW_SELECTION_PENDING))
                for code in (400, 409, 500, "200", True):
                    self.assertNotIn(self.pair(body, p, code), (Kind.TERMINAL_OK, Kind.DRAW_SELECTION_PENDING))

    def test_required_fields_fail_closed(self):
        for body in cases():
            p = context(body)
            snap = ("snapshot", "state") if p.expected_battle_id else ("worldSnapshot",)
            required = [(k,) for k in ("commandId", "commandType", "requestFingerprint", "ok", "status", "verification")]
            required += [("verification", k) for k in ("accepted", "executed", "effectObserved", "evidenceType",
                                                       "beforeSequence", "afterSequence", "beforeStateHash", "afterStateHash")]
            required += [snap] + [snap + (k,) for k in ("sessionId", "sequence", "stateHash")]
            if p.expected_battle_id:
                required += [("snapshot",)]
                if "battleTerminal" not in body["verification"]:
                    required.append(snap + ("battleId",))
            for path in required:
                for value in BAD + ("e" * 64,):
                    if value is True and path[-1] in ("ok", "accepted", "executed", "effectObserved"):
                        continue
                    with self.subTest(command=p.command_type, kind=body["verification"]["evidenceType"],
                                      path=path, value=repr(value) if value is not MISSING else "deleted"):
                        bad = mutate(body, path, value)
                        result = self.pair(bad, p)
                        self.assertIn(result, (Kind.UNKNOWN, Kind.SAFE_STOP, Kind.TERMINAL_REJECT_CLEAN))

    def test_random_json_never_throws_or_diverges(self):
        rng = random.Random(SEED)
        for body in cases():
            p = context(body)
            keys = list(paths(body))
            for i in range(128):
                path = rng.choice(keys)
                bad = mutate(body, path, rng.choice(BAD))
                with self.subTest(command=p.command_type, iteration=i, path=path):
                    self.pair(bad, p)
            for obj in (None, [], True, 1, "ok", {}):
                self.assertEqual(self.pair(obj, p), Kind.UNKNOWN)

    def test_window_and_conflicting_identity(self):
        for body in cases():
            p = context(body)
            for changes in (dict(beforeSequence=9), dict(afterSequence=10)):
                with self.subTest(command=p.command_type, changes=changes):
                    bad = dict(body, verification=dict(body["verification"], **changes))
                    self.assertEqual(self.pair(bad, p), Kind.UNKNOWN)
            for key in ("snapshot", "worldSnapshot"):
                with self.subTest(command=p.command_type, key=key):
                    self.assertEqual(self.pair(dict(body, **{key: []}), p), Kind.UNKNOWN)
            for version in ("foreign:10:before", "world:" + "9"*5000 + ":before"):
                with self.subTest(command=p.command_type, version=version[:15]):
                    self.assertEqual(self.pair(body, replace(p, submitted_state_version=version)), Kind.UNKNOWN)

    def test_world_transition_and_foreign_proof(self):
        body = receipt("overworld_move_direction", "PROGRAM_MASTER_BATTLE_STARTED", "PROGRAM_MASTER_BATTLE_STARTED")
        body["worldSnapshot"].update(sceneMode="battle", runMeta={"stageKey": "MasterMap2"})
        p = context(body)
        self.assertEqual(self.pair(body, p), Kind.TERMINAL_OK)
        for key, bad in (("evidenceType", []), ("evidenceType", None), ("effectObserved", 1)):
            with self.subTest(key=key):
                self.assertEqual(self.pair(mutate(body, ("verification", key), bad), p), Kind.UNKNOWN)
        for b in cases():
            if b["commandType"] in ("camp_next_stage", "store_buy_item", "char_stat_upgrade_mp", SELECT):
                with self.subTest(command=b["commandType"]):
                    bad = dict(b, verification=dict(b["verification"], battleTerminal={"sourceBattleId": "other"}))
                    self.assertEqual(self.pair(bad, context(b)), Kind.UNKNOWN)

    def test_wave_and_modal_witnesses(self):
        for command in ("play_card", "use_fixed_ability", "end_turn", "use_battle_item"):
            body = receipt(command, "FIRST_WAVE_ACTION_OBSERVED", battle=True)
            state = body["snapshot"]["state"]
            for wave, ready, ended, valid in ((1, True, True, True), (2, False, False, True),
                                               (True, True, True, False), ("2", False, False, False),
                                               (3, False, False, False), (1, False, True, False),
                                               (1, True, False, False), (2, True, False, False)):
                state.update(battleWave=wave, waveRewardReady=ready, battleEnded=ended, inBattle=not ended)
                with self.subTest(command=command, wave=wave, ready=ready, ended=ended):
                    self.assertEqual(self.pair(body, context(body)), Kind.TERMINAL_OK if valid else Kind.UNKNOWN)
        modal = next(b for b in cases() if b.get("modalType") == "SelectSkillList")
        for key, value in (("modalRevision", True), ("unreadableOptionCount", False), ("options", 1)):
            bad = mutate(modal, ("snapshot", "modalSelection", key), value)
            self.assertEqual(self.pair(bad, context(modal)), Kind.UNKNOWN)

    def test_reward_remainder(self):
        full = next(b for b in cases() if "rewardDetail" in b.get("worldSnapshot", {}))
        for index, fact in ((2, "remaining:"), (2, "remaining:keyx0"), (2, "remaining:keyx-1"),
                            (2, "remaining:keyx2147483648"), (3, "gold_gain:-1"), (3, "gold_gain:0"),
                            (4, "soul_gain:2147483648"), (5, "time_money_gain:9223372036854775808"),
                            (5, MISSING)):
            with self.subTest(index=index, fact=fact):
                bad = mutate(full, ("verification", "provenFacts", index), fact)
                self.assertEqual(self.pair(bad, context(full)), Kind.UNKNOWN)
        hidden = mutate(full, ("verification", "provenFacts", 2), "remaining:unidentified")
        self.assertEqual(self.pair(hidden, context(full)), Kind.TERMINAL_OK)

    def test_multiple_deletions_cannot_downgrade_native_receipts(self):
        for body in cases():
            p = context(body)
            bare = dict(protocolVersion=1, commandType=p.command_type, commandId=p.command_id,
                        status="SUCCEEDED", ok=True)
            with self.subTest(command=p.command_type):
                self.assertEqual(self.pair(bare, p), Kind.UNKNOWN)
            required = ("errorCode",) if p.expected_battle_id else ("executionStage", "errorCode")
            for key in required:
                with self.subTest(command=p.command_type, field=key):
                    native = dict(body, protocolVersion=1)
                    del native[key]
                    self.assertEqual(self.pair(native, p), Kind.UNKNOWN)

    def test_disagreeing_identity_and_unclosed_draw(self):
        for body in cases():
            p = context(body)
            for key, value in (("sessionId", "other"), ("commandId", " " + p.command_id),
                               ("commandType", "event_choose"), ("executionStage", "VALIDATING"),
                               ("errorCode", "TIMEOUT"), ("protocolVersion", True)):
                with self.subTest(command=p.command_type, key=key):
                    self.assertEqual(self.pair(dict(body, **{key: value}), p), Kind.UNKNOWN)
            if p.expected_battle_id:
                with self.subTest(command=p.command_type):
                    self.assertEqual(self.pair(dict(body, battleId="foreign"), p), Kind.UNKNOWN)
        draw = next(b for b in cases() if b["commandType"] == SELECT)
        draw["worldSnapshot"]["writeProtection"] = dict(drawWriteBlocked=True, draw=draw_fields(_response()))
        self.assertEqual(self.pair(draw, context(draw)), Kind.UNKNOWN)
        draw["worldSnapshot"]["writeProtection"]["draw"]["stage"] = "LEARNING_VERIFYING"
        self.assertEqual(self.pair(draw, context(draw)), Kind.TERMINAL_OK)
        draw["worldSnapshot"]["sceneMode"] = "select_skill"
        self.assertEqual(self.pair(draw, context(draw)), Kind.UNKNOWN)

    def test_wave_flags_require_boolean_values(self):
        wave = next(b for b in cases() if b["verification"]["evidenceType"] == "FIRST_WAVE_ACTION_OBSERVED")
        state = wave["snapshot"]["state"]
        state.update(battleWave=2, inBattle=True, battleEnded=False)
        for invalid in (0, "", [], 1):
            state["waveRewardReady"] = invalid
            with self.subTest(invalid=invalid):
                self.assertEqual(self.pair(wave, context(wave)), Kind.UNKNOWN)

    def test_factored_success_and_partial_identity(self):
        body = receipt("camp_next_stage", "CAMP_NEXT_STAGE_ENTERED", "CAMP_NEXT_STAGE_ENTERED")
        p = context(body)
        v = body["verification"]
        v.update(riskTier="IRREVERSIBLE", retryPolicy="DO_NOT_RETRY_SAME_INTENT", provenFacts=["left_camp"])
        self.assertEqual(self.pair(body, p), Kind.TERMINAL_OK)
        for key, bad in (("riskTier", []), ("retryPolicy", "SAFE_TO_RETRY"),
                         ("provenFacts", [False]), ("openQuestions", ["unverified"])):
            with self.subTest(field=key):
                self.assertEqual(self.pair(dict(body, verification=dict(v, **{key: bad})), p), Kind.UNKNOWN)
        body.update(commandType="reward_claim_all", status="OUTCOME_UNKNOWN", ok=False,
                    errorCode="REWARD_CLAIM_PARTIAL", executionStage="SIDE_EFFECT_POSSIBLE")
        v.update(evidenceType="FACTORED_PARTIAL_EFFECT", lifecyclePhase="REWARD_CLAIM_PARTIAL",
                 effectObserved=False, provenFacts=["delivered:keyx1"], openQuestions=["missing"])
        p = context(body)
        self.assertEqual(classify_recorded_command_result(body, 200, p).kind, Kind.SAFE_STOP)
        for bad in (dict(body, requestFingerprint="e"*64), dict(body, worldSnapshot={"sessionId": "other"})):
            with self.subTest(fingerprint=bad["requestFingerprint"]):
                self.assertEqual(classify_recorded_command_result(bad, 200, p).kind, Kind.UNKNOWN)

    def test_invalid_history_scope_and_defeat_recheck(self):
        body = receipt("camp_next_stage", "CAMP_NEXT_STAGE_ENTERED", "CAMP_NEXT_STAGE_ENTERED")
        for slot, index in (("Save1", False), ("SaveX", 1)):
            body["worldSnapshot"]["activeSaveSlot"] = dict(slotName=slot, index=index)
            with self.subTest(slot=slot):
                p = replace(context(body), grant_slot=slot)
                self.assertEqual(classify_recorded_command_result(body, 200, p).kind, Kind.UNKNOWN)
        outside = dict(sessionId="s2-test", sequence=15, status="outside", inBattle=False, stateHash="h")
        for terminal in (None, [], {}, dict(sessionId="s2-test")):
            with self.subTest(terminal=terminal):
                body["verification"] = dict(evidenceType="BATTLE_DEFEAT_SETTLED", battleTerminal=terminal)
                result = ClassifiedResult(Kind.TERMINAL_OK, "SUCCEEDED")
                self.assertFalse(is_later_outside_defeat_snapshot(body, result, outside))

    def test_endgame_malformed_actions(self):
        end = receipt("endgame_master_portal_enter", "UNKNOWN_SPACE_ENTERED", "UNKNOWN_SPACE_ENTERED")
        end["worldSnapshot"].update(sceneMode="modal_popup", runMeta=dict(stageKey="MasterMap"),
                                    overworld=dict(stageKey="MasterMap", worldX=1, worldY=1),
                                    decisionReadiness="READY", availableWorldActions=1)
        self.assertEqual(self.pair(end, context(end)), Kind.UNKNOWN)


class DrawTests(unittest.TestCase):
    def test_bound_leases_retain_the_native_fingerprint(self):
        gate = GovernanceGate()
        for command, payload in ((PURCHASE, {}), (SELECT, _payload(_response(False)))):
            with self.subTest(command=command):
                if command == SELECT:
                    gate = GovernanceGate()
                    self.assertTrue(gate.adopt_draw_purchase(_response(), "buy", _live_purchase()))
                lease = gate.evaluate_action(command, payload, command_id="bound", expected_session_id="s2-test",
                                             expected_sequence=10, expected_state_hash="before", acquire_lease=True)
                self.assertTrue(lease.allowed)
                self.assertTrue(gate.active_command.request_fingerprint)

    def test_pending_world_cannot_predate_the_receipt_snapshot(self):
        purchase = next(b for b in cases() if b["commandType"] == PURCHASE)
        self.assertFalse(draw_purchase_is_current(purchase, _live_purchase()))
        self.assertTrue(draw_purchase_is_current(purchase, purchase["worldSnapshot"]))

    def test_malformed_draw_world_cannot_become_pending(self):
        purchase = next(b for b in cases() if b["commandType"] == PURCHASE)
        for key in ("drawVersion", "candidateSetId"):
            bad = mutate(purchase, ("worldSnapshot", "writeProtection", "draw", key), "e"*32)
            self.assertEqual(live(bad, context(purchase)).kind, Kind.UNKNOWN)

    def test_native_factored_draw_live_history_parity(self):
        for purchase, question in ((True, "awaiting_player_draw_skill_choice"),
                                   (False, "EXACT_DELTA_AWAITING_MODAL_CLOSE")):
            body = next(b for b in cases() if b["commandType"] == (PURCHASE if purchase else SELECT))
            facts = ["draw_operation:" + "a"*32]
            facts += (["soulstones_paid:2", "draw_selection_modal_opened"] if purchase else
                      ["skill_written:S_LucyD_2", "learning_modal_closed"])
            body["verification"].update(riskTier="IRREVERSIBLE", retryPolicy="DO_NOT_RETRY_SAME_INTENT",
                                        provenFacts=facts, openQuestions=[question])
            p = context(body)
            with self.subTest(purchase=purchase):
                result = live(body, p)
                self.assertEqual(result.kind, Kind.DRAW_SELECTION_PENDING if purchase else Kind.TERMINAL_OK)
                self.assertEqual(result, classify_recorded_command_result(body, 200, p))
                if not purchase:
                    unbound = replace(p, submitted_state_version=None)
                    self.assertEqual(live(body, unbound).kind, Kind.UNKNOWN)
                    self.assertEqual(classify_recorded_command_result(body, 200, unbound).kind, Kind.UNKNOWN)
                for code in (None, 200):
                    for bad in (dict(body, requestFingerprint="e"*64),
                                mutate(body, ("verification", "draw", "sessionId"), "other"),
                                mutate(body, ("verification", "retryPolicy"), "SAFE_TO_RETRY"),
                                mutate(body, ("verification", "openQuestions"), ["foreign"]),
                                mutate(body, ("verification", "provenFacts", 1), "other")):
                        self.assertEqual(live(bad, p).kind, Kind.UNKNOWN)
                        self.assertEqual(classify_recorded_command_result(bad, code, p).kind, Kind.UNKNOWN)

    def test_interrupted_selection_never_rebuys_or_retries(self):
        gate = GovernanceGate()
        buy, select = _response(), _response(False)
        self.assertTrue(gate.adopt_draw_purchase(buy, "buy", _live_purchase()))
        payload = _payload(select)
        for key in ("drawVersion", "drawCandidateSetId", "drawCandidateId"):
            self.assertFalse(gate.evaluate_action(SELECT, dict(payload, **{key: "d"*32})).allowed)
        lease = gate.evaluate_action(SELECT, payload, command_id="select", acquire_lease=True)
        self.assertTrue(lease.allowed)
        gate.mark_transport_unknown("select", None, "timeout", lease.lease_token, payload_binding(SELECT, payload))
        for command, request in ((PURCHASE, {}), (SELECT, payload)):
            self.assertFalse(gate.evaluate_action(command, request, command_id="retry", acquire_lease=True).allowed)
        pending = gate.get_pending_unknown("select")
        for path in (("worldSnapshot",), ("verification", "beforeStateHash"), ("verification", "afterStateHash")):
            changed = mutate(select, path, MISSING)
            self.assertEqual(live(changed, pending).kind, Kind.UNKNOWN)
            self.assertEqual(classify_recorded_command_result(changed, 200, pending).kind, Kind.UNKNOWN)
        for field in ("candidateSetId", "drawVersion", "operationId", "purchaseCommandId"):
            changed = mutate(select, ("verification", "draw", field), "d"*32)
            self.assertEqual(classify_recorded_command_result(changed, 200, pending).kind, Kind.UNKNOWN)
        self.assertEqual(classify_recorded_command_result(select, 200, pending).kind, Kind.TERMINAL_OK)

    def test_partial_draw_can_only_stop_the_bound_request(self):
        body = _response()
        draw_fields(body).update(stage="PARTIAL", verificationStatus="PARTIAL",
                                 observedEffect="NONFINAL_NATIVE_DELTA", reason="PURCHASE_DELTA_NOT_EXACT")
        draw_fields(body)["after"]["purchaseCount"] = 0
        body["verification"].update(lifecyclePhase="PARTIAL", effectObserved=False)
        body.update(ok=False, status="OUTCOME_UNKNOWN", errorCode="DRAW_PARTIAL", executionStage="SIDE_EFFECT_POSSIBLE")
        p = context(body)
        for pending, expected in ((p, Kind.SAFE_STOP), (replace(p, request_fingerprint="e"*64), Kind.UNKNOWN),
                                  (replace(p, session_id="other"), Kind.UNKNOWN)):
            with self.subTest(expected=expected, session=pending.session_id):
                result = live(body, pending, 500)
                self.assertEqual(result, classify_recorded_command_result(body, 200, pending))
                self.assertEqual(result.kind, expected)

    def test_continuity_is_total(self):
        buy, select = _response(), _response(False)
        for bad in BAD:
            if bad is not MISSING:
                with self.subTest(world=bad):
                    self.assertFalse(draw_purchase_is_current(buy, bad))
            for key in ("evidenceSequence", "candidates", "after"):
                if key == "evidenceSequence" and type(bad) is int and bad == 1:
                    continue  # The first native sequence is valid.
                with self.subTest(field=key, value=bad):
                    purchase = mutate(draw_fields(buy), (key,), bad)
                    self.assertFalse(selection_matches_purchase(select, purchase))
        for field in ("drawVersion", "candidateSetId", "sessionId"):
            world = _live_purchase()
            world["writeProtection"]["draw"][field] = "e"*32
            self.assertFalse(draw_purchase_is_current(buy, world))
        world = _live_purchase()
        world["writeProtection"]["draw"]["candidates"][0]["nativeSkillKey"] = "other"
        self.assertFalse(draw_purchase_is_current(buy, world))

    def test_selection_counters(self):
        for key, value in (("soulstones", INT_MAX + 1), ("purchaseCount", 9), ("purchaseCount", 0)):
            body = _response(False)
            for sample in ("before", "after"):
                draw_fields(body)[sample][key] = value
            self.assertEqual(live(body, replace(context(body), submitted_state_version=None)).kind, Kind.UNKNOWN)


class DeltaTests(unittest.TestCase):
    def test_exact_native_int_boundaries(self):
        def valid(command, fields):
            return CommandOutcomeEvidence("cmd", command, APPLIED, fields, "observed").is_valid()

        for value in (-2, INT_MAX - 1, INT_MAX, 2**64):
            fields = mp()
            fields["before"]["effectiveAp"] = value
            fields["after"]["effectiveAp"] = value + 1
            with self.subTest(ap=value):
                self.assertEqual(valid("char_stat_upgrade_mp", fields), value == INT_MAX - 1)
        for value in (INT_MAX, INT_MAX + 1, -1, False, "5"):
            fields = dict(itemDelivered=True, expectedCost=value, goldDelta=value)
            with self.subTest(cost=value):
                self.assertEqual(valid("store_buy_item", fields), value == INT_MAX)
        reward = dict(rewardClosed=True, rewardContainerReadable=True, expectedGoldGain=1, actualGoldGain=1,
                      expectedSoulGain=1, actualSoulGain=1, expectedItems={"key": 1}, deliveredItems={"key": 1})
        for command, fields in (("reward_claim_all", reward), ("char_stat_upgrade_mp", mp()),
                                ("equip_inventory_item", dict(equipSlotObserved="A", inventorySlotObserved="B"))):
            self.assertTrue(valid(command, fields))
            for path in paths(fields):
                for value in (None, MISSING, True, INT_MAX + 1):
                    # Native full delivery compares each expected key as a minimum.
                    if path == ("expectedItems", "key") and value is MISSING:
                        continue
                    if value is True and path[-1] in ("rewardClosed", "rewardContainerReadable"):
                        continue
                    with self.subTest(command=command, path=path, value=value):
                        self.assertFalse(valid(command, mutate(fields, path, value)))
        # There is no native XP-only reconciliation schema.
        for delta in (-1, 0, 1, 2**63, None, False):
            self.assertFalse(valid("char_stat_level_up", dict(experienceDelta=delta)))

    def test_malformed_reconciliation_versions(self):
        report = ReconciliationReport(1, "cmd", "bridge_readonly_reconcile", True, "world:12:hash", True, True)
        self.assertTrue(report.is_valid())
        for version in ("world:", "world:-1:h", "world:true:h", "world:1:hash_err", "world:1:h:extra",
                        f"world:{LONG_MAX + 1}:h"):
            with self.subTest(version=version):
                self.assertFalse(replace(report, observed_state_version=version).is_valid())
