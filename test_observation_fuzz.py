"""Deterministic offline checks of the JSON observation transport."""

import hashlib
import json
import random
import subprocess
import sys
import unittest
from copy import deepcopy
from pathlib import Path

from agent_observation import ObservationCache, apply_delta, observation_scope


SEED = 0x6A25518
SPECIAL = '雪🧭\\/\n\t"\0e\u0301'


def wire(value):
    return json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(",", ":"),
                      allow_nan=False).encode("utf-8")


def digest(view):
    return hashlib.sha256(wire(view)).hexdigest()


def snapshot(**fields):
    return dict(viewVersion=1, kind="world", receipt={"sessionId": "A", "stateHash": "H"},
                world={"sceneMode": "camp"}, **fields)


def replay(previous, frame):
    """Independent consumer using only the public replacement protocol."""
    if "view" in frame:
        return deepcopy(frame["view"])
    view = deepcopy(previous)
    for key in frame["removed"]:
        del view[key]
    view.update(deepcopy(frame["changed"]))
    return view


def tree(rng, depth=3):
    if not depth or rng.randrange(3) == 0:
        return rng.choice([None, False, True, 1, 1.0, -0.0, rng.randrange(-500, 500), "", SPECIAL])
    items = [tree(rng, depth - 1) for _ in range(rng.randrange(4))]
    return items if rng.randrange(2) else dict(zip([SPECIAL, "", "nested"], items))


def sequence(rng):
    """Four runs per trace. Keep receipt hashes fixed across edits and no-ops."""
    kind = rng.choice(["world", "battle"])
    for run in range(4):
        view = snapshot(party=[], modal={SPECIAL: tree(rng)}, optional=tree(rng))
        view["kind"] = kind
        if kind == "battle":
            del view["world"]
            view["battle"] = {"hand": [tree(rng)]}
            view["receipt"]["battleId"] = str(run)
        else:
            view["world"]["sceneMode"] = rng.choice(["camp", "overworld"])
        yield view
        view["party"].append({"stats": [tree(rng)], "name": SPECIAL})
        view["modal"] = None
        yield view
        del view["modal"]
        del view["party"][0]["name"]
        view["party"][0]["stats"][:] = [tree(rng), tree(rng)]
        view["party"][0][SPECIAL] = tree(rng)
        yield view
        view["party"].clear()
        view[SPECIAL] = tree(rng)
        del view["optional"]
        yield view
        yield dict(reversed(list(view.items())))  # same revision, reordered object
        kind = "world" if kind == "battle" else "battle"


class ObservationFuzzTests(unittest.TestCase):
    def test_round_trip(self):
        for case in range(256):
            cache = ObservationCache()
            client = None
            for step, view in enumerate(sequence(random.Random(SEED + case))):
                with self.subTest(seed=SEED + case, step=step):
                    expected = wire(view)
                    since = client and client["revision"]
                    frame = json.loads(wire(cache.observe(view, observation_scope(view), since)))
                    self.assertEqual(digest(view), frame["revision"])
                    self.assertEqual(step % 5 == 0, "view" in frame)
                    if "view" in frame:
                        client = frame
                    else:
                        self.assertEqual(since, frame["base"])
                        old = client["view"]
                        self.assertEqual(sorted(old.keys() - view.keys()), frame["removed"])
                        self.assertEqual({k for k in view if k not in old or wire(view[k]) != wire(old[k])},
                                         set(frame["changed"]))
                        self.assertEqual(expected, wire(replay(old, frame)))
                        client = apply_delta(client, frame)
                    self.assertEqual(expected, wire(client["view"]))
                    self.assertEqual(view, client["view"])

    def test_deep_leaf_replace_and_delete(self):
        cache = ObservationCache()
        client = None
        for leaf in [{SPECIAL: [1]}, {SPECIAL: [True]}, {SPECIAL: None}, {}]:
            for _ in range(48):
                leaf = {"node": [leaf]}
            view = snapshot(party=leaf)
            frame = cache.observe(view, observation_scope(view), client and client["revision"])
            client = apply_delta(client, frame) if client else frame
            self.assertEqual(wire(view), wire(client["view"]))

    def test_interleaved_pollers_and_lost_responses(self):
        rng = random.Random(SEED)
        clients = [None] * 4
        cache = ObservationCache()
        last_sent = None
        for i in range(400):
            who = rng.randrange(len(clients))
            retained = clients[who]
            since = retained and retained["revision"]
            view = snapshot(sequence=i, party=tree(rng))
            frame = cache.observe(view, observation_scope(view), since)
            with self.subTest(step=i, client=who):
                self.assertEqual(since is None or since != last_sent, "view" in frame)
                last_sent = digest(view)
                if rng.randrange(4):  # drop before acknowledging
                    clients[who] = frame if "view" in frame else apply_delta(retained, frame)
                    self.assertEqual(wire(view), wire(clients[who]["view"]))

    def test_invalid_since_and_scope_changes_force_full(self):
        cache = ObservationCache()
        view = snapshot()
        scope = observation_scope(view)
        revision = cache.observe(view, scope)["revision"]
        future = digest(snapshot(sequence=2))
        for since in [None, "", 0, True, [], {}, [revision], revision[:-1], revision + "\n",
                      revision.upper(), SPECIAL, "0" * 64, future]:
            with self.subTest(since=since):
                self.assertEqual({"view": view, "revision": revision}, cache.observe(view, scope, since))
        for other in [dict(view, receipt={"sessionId": "B"}), dict(view, world={"sceneMode": "shop"}),
                      dict(view, receipt=dict(view["receipt"], battleId="B"))]:
            cache.observe(view, scope)
            self.assertEqual(other, cache.observe(other, observation_scope(other), revision)["view"])

    def test_bound_identity_and_eviction(self):
        cache = ObservationCache()
        view = snapshot()
        scope = observation_scope(view)
        first = cache.observe(view, scope, binding=("candidate", 1))
        changed = cache.observe(view, scope, first["revision"], binding=("candidate", 2))
        self.assertNotEqual(first["revision"], changed["revision"])
        self.assertEqual({}, changed["changed"])
        self.assertIsNone(ObservationCache().load_baseline(first))
        with self.assertRaises(ValueError):
            apply_delta(first, changed)
        other = snapshot(party=[SPECIAL])
        cache.observe(other, scope, binding=("candidate", 1))
        self.assertEqual(other, cache.observe(other, scope, first["revision"], binding=("candidate", 1))["view"])

    def test_cross_process_json_handoff(self):
        old = snapshot(party=[SPECIAL], obsolete=None)
        new = snapshot(party=[SPECIAL, True])
        full = ObservationCache().observe(old, observation_scope(old))
        script = """
import json, sys
sys.path.insert(0, '.')
from agent_observation import ObservationCache, observation_scope
saved, latest = json.load(sys.stdin)
cache = ObservationCache()
since = cache.load_baseline(saved)
saved['view']['party'].append(True)
print(json.dumps(cache.observe(latest, observation_scope(latest), since)))
"""
        output = subprocess.check_output(
            [sys.executable, "-I", "-B", "-X", "utf8", "-c", script],
            cwd=Path(__file__).parent, input=wire([full, new]), timeout=10,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        delta = json.loads(output)
        self.assertEqual(["obsolete"], delta["removed"])
        self.assertEqual(wire(new), wire(apply_delta(full, delta)["view"]))

    def test_corrupt_patches_are_rejected_atomically(self):
        old = snapshot(party=[1], obsolete=[])
        latest = snapshot(party=[True])
        cache = ObservationCache()
        full = cache.observe(old, observation_scope(old))
        delta = cache.observe(latest, observation_scope(latest), full["revision"])
        other = dict(latest, kind="battle")
        corrupt = [None, [], {}, full, dict(delta, view=latest), dict(delta, base=digest(latest)),
                   dict(delta, revision=full["revision"]), dict(delta, changed={"party": [1]}),
                   dict(delta, changed=[]), dict(delta, removed="obsolete"), dict(delta, removed=[[]]),
                   dict(delta, removed=["missing"]), dict(delta, removed=["obsolete"] * 2),
                   dict(delta, removed=["obsolete", "party"]), dict(delta, removed=[]),
                   dict(delta, changed=dict(delta["changed"], kind="battle"), revision=digest(other))]
        corrupt.extend({k: v for k, v in delta.items() if k != missing} for missing in delta)
        before = wire(full)
        for patch in corrupt:
            with self.subTest(patch=patch), self.assertRaises(ValueError):
                apply_delta(full, patch)
            self.assertEqual(before, wire(full))
        with self.assertRaises(ValueError):
            apply_delta(dict(full, view=dict(old, party=[9])), delta)
        result = apply_delta(full, delta)
        self.assertEqual(wire(latest), wire(result["view"]))
        result["view"]["party"].clear()
        self.assertEqual([True], delta["changed"]["party"])


class ObservationRegressionTests(unittest.TestCase):
    def test_json_distinct_equal_python_values(self):
        for old, new in [(1, True), (False, 0), (1, 1.0), (-0.0, 0.0)]:
            with self.subTest(old=old, new=new):
                cache = ObservationCache()
                first = cache.observe({"party": [{"x": old}]}, ())
                latest = {"party": [{"x": new}]}
                delta = cache.observe(latest, (), first["revision"])
                self.assertEqual(wire(latest), wire(replay(first["view"], delta)))

    def test_lost_projection_change_with_identical_binding(self):
        cache = ObservationCache()
        first = cache.observe({"x": 1}, (), binding="same")
        cache.observe({"x": 2}, (), first["revision"], binding="same")  # lost
        next_frame = cache.observe({"x": 2}, (), first["revision"], binding="same")
        self.assertEqual({"x": 2}, replay(first["view"], next_frame))

    def test_journal_can_hide_actions_without_changing_bound_revision(self):
        cache = ObservationCache()
        first = cache.observe({"actions": {"enabled": ["camp_open"]}}, (), binding="same")
        locked = {"actions": {"enabled": []}}
        lost = cache.observe(locked, (), first["revision"], binding="same")
        self.assertEqual(first["revision"], lost["revision"])
        next_frame = cache.observe(locked, (), first["revision"], binding="same")
        self.assertEqual(locked, replay(first["view"], next_frame))

    def test_response_mutation_does_not_edit_reused_input(self):
        cache = ObservationCache()
        view = snapshot(party=[1])
        first = cache.observe(view, ())
        first["view"]["party"].clear()
        self.assertEqual([1], view["party"])
        view["party"].append(2)
        delta = cache.observe(view, (), first["revision"])
        delta["changed"]["party"].clear()
        self.assertEqual([1, 2], view["party"])
        self.assertEqual({}, cache.observe(snapshot(party=[1, 2]), (), delta["revision"])["changed"])

    def test_invalid_serialized_baselines(self):
        view = snapshot()
        bad_version = dict(view, viewVersion=True)
        for envelope in [
            dict(view=view, revision=digest(view), base="wrong", changed={}, removed=[]),
            dict(view=bad_version, revision=digest(bad_version)),
            dict(view=snapshot(text="\ud800"), revision="invalid"),
        ]:
            with self.subTest(envelope=envelope):
                self.assertIsNone(ObservationCache().load_baseline(envelope))
