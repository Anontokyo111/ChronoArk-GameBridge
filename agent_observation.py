"""Transport successive player views to a single consumer with an explicit baseline."""

import hashlib
import json
from copy import deepcopy


def _wire(value):
    return json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(",", ":"), allow_nan=False)


def _revision(view):
    return hashlib.sha256(_wire(view).encode("utf-8")).hexdigest()


def _sections(view):
    # Immutable comparison keys distinguish e.g. true, 1 and 1.0 even in nested lists.
    return {key: _wire(value) for key, value in view.items()}


def delta_scope(view):
    # A transport delta replaces entire changed sections, including the map.
    # Executable revisions additionally require the map identity below.
    receipt = view["receipt"]
    world = view.get("world") or {}
    # The second boss keeps the battle ID but starts a new entity registry.
    # compact_view copies state.battleWave into battle without renumbering it.
    battle = view.get("battle") or {}
    return (view["viewVersion"], view["kind"], receipt.get("sessionId"),
            receipt.get("expectedBattleId"), receipt.get("battleId"), _wire(battle.get("battleWave")),
            world.get("sceneMode"),
            _wire(world.get("activeSaveSlot")))


def observation_scope(view):
    world, area = view.get("world") or {}, view.get("map") or {}
    run = world.get("runMeta") or {}
    keys = ("stageKey", "mapId", "mapKey", "stageId", "floorId")
    return delta_scope(view) + (run.get("stageKey"),) + tuple(part.get(k) for part in (world, area) for k in keys)


def _checked_view(envelope):
    if not isinstance(envelope, dict) or {"changed", "removed", "base"}.intersection(envelope):
        return None
    view = envelope.get("view")
    if not isinstance(view, dict) or not isinstance(view.get("receipt"), dict):
        return None
    if type(view.get("viewVersion")) is not int or view["viewVersion"] != 1:
        return None
    if view.get("kind") not in ("world", "battle"):
        return None
    if any(view.get(k) is not None and not isinstance(view[k], dict) for k in ("world", "battle")):
        return None
    try:
        if _revision(view) == envelope.get("revision"):
            return view
    except (TypeError, ValueError, RecursionError):
        pass
    return None


def apply_delta(baseline, delta):
    """Return a new full envelope for a content-hashed view. Reject opaque bound revisions."""
    view = _checked_view(baseline)
    if view is None or not isinstance(delta, dict) or set(delta) != {"base", "revision", "changed", "removed"}:
        raise ValueError("invalid baseline or delta envelope")
    changed, removed = delta["changed"], delta["removed"]
    if delta["base"] != baseline["revision"] or not isinstance(changed, dict) or not isinstance(removed, list):
        raise ValueError("invalid delta base or sections")
    if (not all(isinstance(k, str) for k in changed)
            or not all(isinstance(k, str) and k in view and k not in changed for k in removed)
            or len(set(removed)) != len(removed)):
        raise ValueError("invalid delta keys")
    updated = view.copy()
    for key in removed:
        del updated[key]
    updated.update(changed)
    result = {"view": updated, "revision": delta["revision"]}
    if _checked_view(result) is None or _wire(observation_scope(view)) != _wire(observation_scope(updated)):
        raise ValueError("delta revision or scope mismatch")
    return deepcopy(result)


class ObservationCache:
    """Retains one view. A missing or stale acknowledgment always gets a full view."""

    def __init__(self):
        self._sections = None
        self._revision = None
        self._scope = None

    def load_baseline(self, envelope):
        """Accept a consumer-retained full observation if its content matches its revision."""
        view = _checked_view(envelope)
        if view is None:
            return None
        self._sections = _sections(view)
        self._scope = _wire(observation_scope(view))
        self._revision = envelope["revision"]
        return self._revision

    def observe(self, view, scope, since=None, *, binding=None):
        # Bind both the projection and the full candidate identities. MCP journal
        # locks can suppress enabled actions without invalidating the command
        # revision, so always replace that section, even after a lost response.
        actions = view.get("actions")
        refresh_actions = binding is not None and isinstance(actions, dict) and "enabled" in actions
        projection = dict(view, actions=dict(actions, enabled=[])) if refresh_actions else view
        revision = _revision(view if binding is None else (binding, projection))
        sections = _sections(view)
        scope = _wire(scope)
        previous = self._sections
        if isinstance(since, str) and since == self._revision and scope == self._scope and previous is not None:
            result = {
                "base": since,
                "revision": revision,
                "changed": {k: v for k, v in view.items()
                            if sections[k] != previous.get(k) or (refresh_actions and k == "actions")},
                "removed": sorted(previous.keys() - view.keys()),
            }
        else:
            result = {"revision": revision, "view": view}
        result = deepcopy(result)
        self._sections = sections
        self._revision = revision
        self._scope = scope
        return result
