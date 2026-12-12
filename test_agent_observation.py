import unittest

from agent_observation import ObservationCache, observation_scope


class ObservationCacheTests(unittest.TestCase):
    def test_saved_full_envelope_can_be_used_by_another_process(self):
        view = {"viewVersion": 1, "kind": "world", "receipt": {"sessionId": "A"},
                "world": {"sceneMode": "camp"}, "party": ["Azar"]}
        first = ObservationCache().observe(view, observation_scope(view))
        fresh = ObservationCache()
        revision = fresh.load_baseline(first)
        self.assertEqual(first["revision"], revision)
        self.assertEqual({}, fresh.observe(view, observation_scope(view), revision)["changed"])
        first["view"]["party"].append("Other")
        self.assertIsNone(ObservationCache().load_baseline(first))

    def test_acknowledged_delta_reconstructs_view_including_removed_sections(self):
        cache = ObservationCache()
        scope = ("world", "session", None, "overworld")
        initial = {"party": [{"hp": 4}], "shop": {}, "receipt": {"sequence": 1}}
        latest = {"party": [{"hp": 4}], "receipt": {"sequence": 2}, "choices": []}
        first = cache.observe(initial, scope)
        delta = cache.observe(latest, scope, first["revision"])
        restored = first["view"].copy()
        for key in delta["removed"]:
            del restored[key]
        restored.update(delta["changed"])
        self.assertEqual(latest, restored)
        self.assertNotIn("party", delta["changed"])
        self.assertEqual(first["revision"], delta["base"])
        self.assertEqual({}, cache.observe(latest, scope, delta["revision"])["changed"])

    def test_missed_response_scene_switch_or_new_client_returns_full_view(self):
        cache = ObservationCache()
        first = cache.observe({"receipt": 1}, ("world", "first"))
        second = cache.observe({"receipt": 2}, ("world", "first"), first["revision"])
        stale = cache.observe({"receipt": 3}, ("world", "first"), first["revision"])
        self.assertIn("view", stale)
        scene = cache.observe({"receipt": 3}, ("world", "second"), stale["revision"])
        self.assertIn("view", scene)
        self.assertIn("view", ObservationCache().observe({"receipt": 2}, (), second["revision"]))

    def test_mutating_returned_view_does_not_change_retained_baseline(self):
        cache = ObservationCache()
        first = cache.observe({"party": ["Azar"]}, ())
        first["view"]["party"].clear()
        delta = cache.observe({"party": []}, (), first["revision"])
        self.assertEqual({"party": []}, delta["changed"])
