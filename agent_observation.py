"""Transport successive player views to a single consumer with an explicit baseline."""

import hashlib
import json
from copy import deepcopy


def _revision(view):
    data = json.dumps(view, ensure_ascii=False, sort_keys=True, separators=(",", ":"))
    return hashlib.sha256(data.encode("utf-8")).hexdigest()


def observation_scope(view):
    receipt = view["receipt"]
    return (view["viewVersion"], view["kind"], receipt.get("sessionId"),
            receipt.get("battleId"), (view.get("world") or {}).get("sceneMode"))


class ObservationCache:
    """Retains one view. A missing or stale acknowledgment always gets a full view."""

    def __init__(self):
        self._view = None
        self._revision = None
        self._scope = None

    def load_baseline(self, envelope):
        """Accept a consumer-retained full observation if its content matches its revision."""
        if not isinstance(envelope, dict):
            return None
        view = envelope.get("view")
        if not isinstance(view, dict) or not isinstance(view.get("receipt"), dict):
            return None
        if view.get("kind") not in ("world", "battle") or view.get("viewVersion") != 1:
            return None
        if view.get("world") is not None and not isinstance(view["world"], dict):
            return None
        revision = _revision(view)
        if revision != envelope.get("revision"):
            return None
        self._scope = observation_scope(view)
        self._revision = revision
        self._view = deepcopy(view)
        return revision

    def observe(self, view, scope, since=None, *, binding=None):
        # A lossy transport projection must still bind its full candidate identities.
        revision = _revision(view if binding is None else binding)
        previous = self._view
        if since is not None and since == self._revision and scope == self._scope and previous is not None:
            result = {
                "base": since,
                "revision": revision,
                "changed": {k: v for k, v in view.items() if k not in previous or v != previous[k]},
                "removed": sorted(previous.keys() - view.keys()),
            }
        else:
            result = {"revision": revision, "view": view}
        self._view = deepcopy(view)
        self._revision = revision
        self._scope = scope
        return result
