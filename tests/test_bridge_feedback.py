"""Player help never changes the underlying receipt or retry policy."""
import unittest
from bridge_control.feedback import MESSAGES, rejection_key, receipt_help, explain


class FeedbackTests(unittest.TestCase):
    def test_phoenix_refusal_is_not_a_pre_execution_rejection(self):
        for command in ("play_card", "use_fixed_ability"):
            body = dict(commandId="one", commandType=command, status="FAILED", ok=False,
                        errorCode="PHOENIX_DONT_ACT", executionStage="COMPLETED", retryable=False,
                        requestFingerprint="bound", snapshot=dict(state=dict(sessionId="game")),
                        verification=dict(accepted=True, executed=True, effectObserved=False,
                                          evidenceType="PHOENIX_DONT_ACT"))
            self.assertIsNone(rejection_key(body, "game", "one", command))
            for state in ("SAFE_STOP", "AUTONOMOUS"):
                msg = receipt_help(body, state, "one", command)
                self.assertEqual(msg["kind"], "phoenix")
                self.assertFalse(msg["autoRetry"])
                self.assertIn("可能已扣费", msg["playerMessage"])
                self.assertIn("Do not retry", msg["nextStep"])
            self.assertEqual(receipt_help(body, "RECONCILIATION_REQUIRED", "one", command)["kind"], "unknown")

    def setUp(self):
        self.receipt = dict(commandId="one", commandType="reward_claim_item", status="REJECTED",
                            requestFingerprint="bound", executionStage="VALIDATING", ok=False,
                            errorCode="INVENTORY_FULL", worldSnapshot={"sessionId": "game"})

    def key(self, **changes):
        return rejection_key(dict(self.receipt, **changes), "game", "one", "reward_claim_item")

    def test_human_control_snapshotless_rejection_is_narrow(self):
        body = dict(self.receipt, worldSnapshot=None, errorCode="HUMAN_CONTROL", executionStage="NOT_STARTED")
        self.assertEqual(self.key(**body), ("game", "one", "reward_claim_item", "bound", "HUMAN_CONTROL"))
        for bad in (dict(errorCode="OTHER"), dict(executionStage="VALIDATING"), dict(verification={}),
                    dict(snapshot={}), dict(sessionId="foreign"), dict(retryable=True),
                    dict(requestFingerprint=""), dict(ok=0), dict(commandType="other"), dict(status="FAILED")):
            with self.subTest(bad=bad):
                self.assertIsNone(self.key(**dict(body, **bad)))
        msg = receipt_help(body, "AUTONOMOUS", "one", verified_rejection=True)
        self.assertEqual(msg["kind"], "human")
        self.assertFalse(msg["autoRetry"])

    def test_validation_rejection_requires_identity_and_no_side_effects(self):
        self.assertIsNotNone(self.key())
        for change in (dict(worldSnapshot=None), dict(worldSnapshot={"sessionId": "other"}),
                       dict(commandId="other"), dict(commandType="other"), dict(ok=True),
                       dict(requestFingerprint=None), dict(executionStage="SIDE_EFFECT_POSSIBLE"),
                       dict(status="FAILED"), dict(verification={"executed": True})):
            with self.subTest(change=change):
                self.assertIsNone(self.key(**change))
        self.assertNotEqual(self.key(), self.key(requestFingerprint="other"))
        flags = dict(accepted=False, executed=False, effectObserved=False)
        self.assertIsNotNone(self.key(verification=flags))
        self.assertIsNone(self.key(verification=dict(flags, openQuestions=["unknown"])))

    def test_ark_passage_exception_requires_native_non_invocation(self):
        flags = dict(accepted=False, executed=False, effectObserved=False,
                     lifecyclePhase="ARK_PASSAGE_NOT_INVOKED", diffSummary="Ark passage invoked=false")
        body = dict(self.receipt, executionStage="NOT_STARTED", requestFingerprint="a"*64,
                    errorCode="ARK_PASSAGE_NOT_REACHED", verification=flags)
        for command in ("field_interact_object", "overworld_interact_nearby"):
            def key(**changes):
                return rejection_key(dict(dict(body, commandType=command), **changes), "game", "one", command)

            self.assertIsNotNone(key())
            for bad in (dict(executionStage="VALIDATING"), dict(executionStage="COMPLETED"),
                        dict(status="FAILED"), dict(ok=0), dict(commandId="other"), dict(commandType="other"),
                        dict(requestFingerprint=" "), dict(sessionId="other"), dict(worldSnapshot=None),
                        dict(worldSnapshot={"sessionId": "other"}), dict(snapshot={"state": {"sessionId": "game"}})):
                with self.subTest(command=command, bad=bad):
                    self.assertIsNone(key(**bad))
            for field in ("accepted", "executed", "effectObserved"):
                for value in (True, 0, None):
                    self.assertIsNone(key(verification=dict(flags, **{field: value})))
            for bad in (dict(lifecyclePhase="ARK_PASSAGE_UNVERIFIED"), dict(evidenceType="NONE_UNVERIFIED"),
                        dict(provenFacts=["invoked"]), dict(openQuestions=["unknown"]), dict(compensationAttempted=True)):
                self.assertIsNone(key(verification=dict(flags, **bad)))
        self.assertIsNone(self.key(**body))

    def test_only_bound_rejections_offer_manual_recovery(self):
        for code, kind in [("INVENTORY_FULL", "inventory"), ("BLOCKED_BY_WALL", "path"),
                           ("STALE_STATE", "refresh"), ("LEARNING_MODAL_STILL_OPEN", "modal")]:
            receipt = dict(self.receipt, errorCode=code)
            self.assertEqual(receipt_help(receipt, "AUTONOMOUS", "one")["kind"], "blocked")
            msg = receipt_help(receipt, "AUTONOMOUS", "one", verified_rejection=True)
            self.assertEqual(msg["kind"], kind)
            self.assertFalse(msg["autoRetry"])

    def test_partial_reward_preserves_success_and_warns_about_remaining_items(self):
        receipt = dict(ok=True, status="SUCCEEDED", verification=dict(
            effectObserved=True, evidenceType="REWARD_PARTIAL_INVENTORY_FULL"))
        self.assertEqual(receipt_help(receipt, "AUTONOMOUS", "one", "reward_claim_all")["kind"], "partial")
        self.assertIsNone(receipt_help(dict(ok=True), "AUTONOMOUS", "one"))
        self.assertIsNone(receipt_help(dict(receipt, status="FAILED"), "AUTONOMOUS", "one", "reward_claim_all"))
        for state, kind in (("SAFE_STOP", "blocked"), ("RECONCILIATION_REQUIRED", "unknown")):
            self.assertEqual(receipt_help(receipt, state, "one", "reward_claim_all")["kind"], kind)

    def test_completed_collision_advises_without_certifying_a_clean_rejection(self):
        command = "overworld_move_tile"
        receipt = dict(self.receipt, commandType=command, executionStage="COMPLETED",
                       errorCode="PATH_BLOCKED_BY_COLLISION", message="movementMode=grid")
        self.assertIsNone(rejection_key(receipt, "game", "one", command))
        msg = receipt_help(receipt, "AUTONOMOUS", "one", command, session="game")
        self.assertIn("绕开障碍", msg["playerMessage"])
        self.assertFalse(msg["autoRetry"])
        for changes in (dict(commandId="other"), dict(worldSnapshot={"sessionId": "other"}),
                        dict(requestFingerprint=None), dict(verification={"executed": True})):
            msg = receipt_help(dict(receipt, **changes), "AUTONOMOUS", "one", command, session="game")
            self.assertEqual(msg["kind"], "blocked")
        msg = receipt_help(receipt, "RECONCILIATION_REQUIRED", "one", command, session="game")
        self.assertEqual(msg["kind"], "unknown")

    def test_public_text_is_bounded_and_excludes_remote_content(self):
        self.assertTrue(all(0 < len(text) <= 32 for text, _ in MESSAGES.values()))
        self.assertIn("GB_HELP[grant]", explain("PLAYER_GRANT_REQUIRED"))
        receipt = dict(self.receipt, message="remote message", errorCode="MOD_ERROR")
        msg = receipt_help(receipt, "AUTONOMOUS", "one", verified_rejection=True)
        self.assertNotIn("remote message", str(msg))
        self.assertNotIn("MOD_ERROR", msg["playerMessage"])
