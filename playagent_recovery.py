"""PlayAgent-local recovery plans. Only ordinary, advertised actions cross the wire."""
from dataclasses import dataclass

COMMAND = "use_inventory_item"
RECOVERY_KEYS = frozenset({"Bread", "Potion_heal"})
MAX_RECOVERY_STEPS = 4


class Replan(ValueError):
    """A local condition failed. Discard all remaining actions."""


def validate_batch(batch):
    if not isinstance(batch, list) or not 1 <= len(batch) <= MAX_RECOVERY_STEPS:
        raise Replan("RECOVERY_INVALID_BATCH")
    for payload in batch:
        if (not isinstance(payload, dict) or set(payload) != {"itemIndex", "charIndex"}
                or any(type(i) is not int or i < 0 for i in payload.values())):
            raise Replan("RECOVERY_INVALID_BINDING")
    return batch


def _row(view, field, index):
    rows = [row for row in view.get(field) or [] if isinstance(row, dict)
            and type(row.get("index")) is int and row["index"] == index]
    if len(rows) != 1 or not isinstance(rows[0].get("key"), str) or not rows[0]["key"]:
        raise Replan("RECOVERY_BINDING_LOST")
    return rows[0]


def _member(view, index):
    member = _row(view, "party", index)
    if sum(row.get("key") == member["key"] for row in view["party"] if isinstance(row, dict)) != 1:
        raise Replan("RECOVERY_AMBIGUOUS_TARGET")
    return member


def _total(view, key):
    if not isinstance(view.get("inventory"), list):
        raise Replan("RECOVERY_INVENTORY_UNKNOWN")
    counts = [i.get("stackCount") for i in view["inventory"] if isinstance(i, dict) and i.get("key") == key]
    if any(type(count) is not int or count < 1 for count in counts):
        raise Replan("RECOVERY_COUNT_UNKNOWN")
    return sum(counts)


def _scope(view, health):
    session = view["receipt"].get("sessionId")
    world = view.get("world") or {}
    field = view.get("map") or {}
    stage = field.get("stageKey")
    slot = world.get("activeSaveSlot")
    if (view["kind"] != "world" or not session or not stage or world.get("sceneMode") != "overworld"
            or view.get("modal") or field.get("movementLocked") or field.get("mapReady") is not True
            or (view.get("readiness") or {}).get("decisionReadiness", "READY") != "READY"
            or health.get("ok") is False or health.get("humanControl") or health.get("actionInFlight") or health.get("inBattle")
            or health.get("sessionId", session) != session):
        raise Replan("RECOVERY_CONTEXT_UNAVAILABLE")
    if health.get("requiresPlayerGrant") and (
            not health.get("grantId") or not health.get("writeSlot") or not isinstance(slot, dict)
            or slot.get("slotName") != health["writeSlot"] or health.get("activeSaveSlot") != health["writeSlot"]):
        raise Replan("RECOVERY_GRANT_UNAVAILABLE")
    return session, stage, slot, health.get("grantId")


@dataclass(frozen=True)
class Binding:
    payload: dict
    item: str
    target: str

    @classmethod
    def bind(cls, view, payload):
        item = _row(view, "inventory", payload["itemIndex"])
        member = _member(view, payload["charIndex"])
        if (item["key"] not in RECOVERY_KEYS or item.get("identified") is not True
                or item.get("usable") is not True):
            raise Replan("RECOVERY_ITEM_UNAVAILABLE")
        matches = [a for a in view["actions"].get("world") or [] if a.get("commandType") == COMMAND
                   and a.get("enabled") is True and not a.get("blockedReason") and a.get("payload") == payload]
        if len(matches) != 1:
            raise Replan("RECOVERY_ACTION_UNAVAILABLE")
        return cls(dict(payload), item["key"], member["key"])


class RecoveryPlan:
    def __init__(self, batch, view, health):
        self.scope = _scope(view, health)
        self.grant_id = self.scope[3]
        self.last_sequence = self._sequence(view)
        self.queue = [Binding.bind(view, payload) for payload in validate_batch(batch)]
        self.previous = None

    @staticmethod
    def _sequence(view):
        sequence = view["receipt"].get("expectedSequence")
        if type(sequence) is not int or sequence < 0:
            raise Replan("RECOVERY_SEQUENCE_UNAVAILABLE")
        return sequence

    def record_settlement(self, result):
        # Older receipts may lack an after-sequence. Keep the submission as the floor.
        world = result.get("worldSnapshot")
        sequences = [result["verification"].get("afterSequence"), result.get("lastObservedSequence")]
        if isinstance(world, dict):
            sequences.append(world.get("sequence"))
        for sequence in sequences:
            if sequence is not None:
                if type(sequence) is not int or sequence < self.last_sequence:
                    return False
                self.last_sequence = sequence
        return True

    @classmethod
    def from_decision(cls, decision, view, health):
        batch = decision.get("recoveryBatch")
        if "recoveryBatch" in decision:
            if set(decision) - {"recoveryBatch", "usage"}:
                raise Replan("RECOVERY_INVALID_BATCH")
            return cls(batch, view, health)
        if decision.get("command_type") == COMMAND and view["kind"] == "world":
            payload = decision.get("payload", {})
            if isinstance(payload, dict) and "charIndex" in payload:
                item = _row(view, "inventory", payload.get("itemIndex"))
                if item["key"] in RECOVERY_KEYS:
                    return cls([payload], view, health)
        return None

    def advance(self, view, health):
        if _scope(view, health) != self.scope:
            raise Replan("RECOVERY_CONTEXT_CHANGED")
        sequence = self._sequence(view)
        if sequence < self.last_sequence:
            raise Replan("RECOVERY_SEQUENCE_REGRESSED")
        if self.previous:
            prior, hp, count = self.previous
            member = _member(view, prior.payload["charIndex"])
            if (member["key"] != prior.target or member.get("incapacitated") is not False
                    or type(member.get("hp")) is not int
                    or member["hp"] <= hp or _total(view, prior.item) != count - 1):
                raise Replan("RECOVERY_EFFECT_MISMATCH")
        if not self.queue:
            return None
        step = self.queue.pop(0)
        if Binding.bind(view, step.payload) != step:
            raise Replan("RECOVERY_BINDING_CHANGED")
        target = _member(view, step.payload["charIndex"])
        hp, cap = target.get("hp"), target.get("maxHp")
        if (type(hp) is not int or type(cap) is not int or cap <= 0 or hp <= 0
                or target.get("incapacitated") is not False):
            raise Replan("RECOVERY_TARGET_UNAVAILABLE")
        if hp >= cap:
            raise Replan("RECOVERY_TARGET_FULL")
        self.previous = step, hp, _total(view, step.item)
        self.last_sequence = sequence
        return {"command_type": COMMAND, "payload": dict(step.payload)}
