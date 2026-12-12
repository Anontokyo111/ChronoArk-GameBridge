"""Player help never changes the underlying receipt or retry policy."""
import unittest
from bridge_control.feedback import MESSAGES, rejection_key, receipt_help, explain


class FeedbackTests(unittest.TestCase):
    def setUp(self):
        self.receipt = dict(commandId="one", commandType="reward_claim_item", status="REJECTED",
                            requestFingerprint="bound", executionStage="VALIDATING", ok=False,
                            errorCode="INVENTORY_FULL", worldSnapshot={"sessionId": "game"})

    def key(self, **changes):
        return rejection_key(dict(self.receipt, **changes), "game", "one", "reward_claim_item")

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
        for state, kind in (("SAFE_STOP", "blocked"), ("RECONCILIATION_REQUIRED", "unknown")):
            self.assertEqual(receipt_help(receipt, state, "one", "reward_claim_all")["kind"], kind)

    def test_public_text_is_bounded_and_excludes_remote_content(self):
        self.assertTrue(all(0 < len(text) <= 32 for text, _ in MESSAGES.values()))
        self.assertIn("GB_HELP[grant]", explain("PLAYER_GRANT_REQUIRED"))
        receipt = dict(self.receipt, message="remote message", errorCode="MOD_ERROR")
        msg = receipt_help(receipt, "AUTONOMOUS", "one", verified_rejection=True)
        self.assertNotIn("remote message", str(msg))
        self.assertNotIn("MOD_ERROR", msg["playerMessage"])
