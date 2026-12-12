"""Action-specific validation for Draw purchase and learning receipts."""

from collections import Counter
import re

PURCHASE = "char_stat_upgrade_draw"
SELECT = "world_select_skill"
PAYLOAD_KEYS = ("drawOperationId", "drawCandidateSetId", "drawCandidateId", "drawVersion")
RECEIPT_KEYS = ("operationId", "candidateSetId", "candidateId", "drawVersion")
ID = re.compile(r"[0-9a-f]{32}")
HASH = re.compile(r"[0-9a-f]{64}")
GUID = re.compile(r"[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}")


def payload_binding(action, payload):
    if action != SELECT or not isinstance(payload, dict) or not any(k in payload for k in PAYLOAD_KEYS):
        return None
    # Missing or malformed fields must not downgrade a Draw selection to a legacy one.
    return tuple(payload.get(key) if type(payload.get(key)) is str else "" for key in PAYLOAD_KEYS)


def draw_fields(body):
    verification = body.get("verification") if isinstance(body, dict) else None
    return verification.get("draw") if isinstance(verification, dict) else None


def draw_purchase_is_current(receipt, world):
    fields = draw_fields(receipt)
    protection = world.get("writeProtection")
    if not isinstance(fields, dict) or not isinstance(protection, dict) or protection.get("drawWriteBlocked") is not True:
        return False
    pending = protection.get("draw")
    seq = world.get("sequence")
    ev_seq = fields.get("evidenceSequence")
    return (
        isinstance(pending, dict) and pending.get("stage") == "SELECTION_PENDING"
        and world.get("sessionId") == fields.get("sessionId")
        and world.get("sceneMode") == "select_skill"
        and _text(world.get("stateHash")) and world["stateHash"].lower() != "hash_err"
        and type(seq) is int and type(ev_seq) is int and seq >= ev_seq
        and all(pending.get(k) == fields.get(k) for k in
                ("operationId", "candidateSetId", "drawVersion", "purchaseCommandId", "sessionId"))
    )


def _matches(pattern, value):
    return type(value) is str and pattern.fullmatch(value) is not None


def _text(value):
    return type(value) is str and bool(value.strip())


def _state(value):
    if not isinstance(value, dict):
        return None
    souls, count, keys = (value.get(k) for k in ("soulstones", "purchaseCount", "lucySkills"))
    if type(souls) is not int or souls < 0 or type(count) is not int or count < 0:
        return None
    if type(keys) is not list or not all(_text(k) for k in keys):
        return None
    return souls, count, Counter(keys)


def _candidates(fields):
    values = fields.get("candidates")
    if type(values) is not list or len(values) != 3:
        return None
    entries = {}
    guids = set()
    for item in values:
        if not isinstance(item, dict):
            return None
        candidate, guid, key = (item.get(k) for k in ("candidateId", "instanceGuid", "nativeSkillKey"))
        if not _matches(ID, candidate) or candidate in entries or not _matches(GUID, guid):
            return None
        if not _text(key) or guid.lower() == key.lower() or guid.lower() in guids:
            return None
        entries[candidate] = (guid, key)
        guids.add(guid.lower())
    return entries


def selection_matches_purchase(response, purchase):
    fields = draw_fields(response)
    if not isinstance(fields, dict) or not isinstance(purchase, dict):
        return False
    return (
        all(fields.get(key) == purchase.get(key) for key in
            ("operationId", "purchaseCommandId", "candidateSetId", "drawVersion", "sessionId", "targetCharacter"))
        and _candidates(fields) == _candidates(purchase)
        and _state(fields.get("before")) == _state(purchase.get("after"))
        and fields["evidenceSequence"] > purchase["evidenceSequence"]
    )


def verified_stage(body, expected_binding=None):
    """Recompute the native deltas and bind selection to the submitted capability."""
    fields = draw_fields(body)
    if not isinstance(fields, dict):
        return None
    verification = body["verification"]
    request_id = body.get("commandId")
    action = body.get("commandType")
    if fields.get("requestId") != request_id or not _text(request_id) or fields.get("actionType") != action:
        return None
    if not _matches(HASH, body.get("requestFingerprint")) or fields.get("targetCharacter") != "Lucy":
        return None
    if any(not _matches(ID, fields.get(k)) for k in ("operationId", "candidateSetId", "drawVersion")):
        return None
    if not _text(fields.get("sessionId")) or not _text(fields.get("purchaseCommandId")):
        return None

    stage = fields.get("stage")
    seq = fields.get("evidenceSequence")
    if type(seq) is not int or seq < 1 or type(verification.get("beforeSequence")) is not int:
        return None
    if seq != verification["beforeSequence"] or verification.get("lifecyclePhase") != stage:
        return None
    if (verification.get("evidenceType") != "DRAW_NATIVE_STATE"
            or verification.get("accepted") is not True or verification.get("executed") is not True):
        return None
    first, second = _state(fields.get("before")), _state(fields.get("after"))
    if first is None or second is None:
        return None
    cost = fields.get("expectedCost")
    if type(cost) is not int:
        return None

    candidates = _candidates(fields)
    status, reason, observed = (fields.get(k) for k in ("verificationStatus", "reason", "observedEffect"))
    if action == PURCHASE:
        if (fields["purchaseCommandId"] != request_id or fields.get("expectedEffect") != "PAY_AND_OPEN_SELECTION"
                or not 0 <= cost <= first[0] or first[1] >= 8
                or any(fields.get(k) is not None for k in ("candidateId", "candidateInstanceGuid", "nativeSkillKey"))):
            return None
        paid = first[0] - second[0] == cost and second[1] - first[1] == 1 and first[2] == second[2]
        if (paid and candidates is not None and stage == "SELECTION_PENDING" and status == "PURCHASE_CONFIRMED"
                and reason == "EXACT_NATIVE_PURCHASE" and observed == "EXACT_PURCHASE_AND_SELECTION"):
            return stage
        partial = (reason == "PAID_WITHOUT_ATTRIBUTED_SELECTION" and paid
                   or reason == "PURCHASE_DELTA_NOT_EXACT" and not paid and first != second)
    elif action == SELECT:
        if (expected_binding is None or tuple(fields.get(k) for k in RECEIPT_KEYS) != expected_binding
                or fields["purchaseCommandId"] == request_id or fields.get("expectedEffect") != "ADD_SELECTED_LUCY_SKILL"
                or cost != 0 or candidates is None or not _matches(ID, fields.get("candidateId"))):
            return None
        identity = fields.get("candidateInstanceGuid"), fields.get("nativeSkillKey")
        if candidates.get(fields["candidateId"]) != identity:
            return None
        key = identity[1]
        exact_skill = second[2] == first[2] + Counter({key: 1})
        same_economy = first[:2] == second[:2]
        if (exact_skill and same_economy and stage == "COMPLETED" and status == "LEARNING_CONFIRMED"
                and reason == "EXACT_NATIVE_LEARNING" and observed == "EXACT_SELECTED_SKILL_ADDED"):
            return stage
        partial = reason == "LEARNING_DELTA_NOT_VERIFIED" and (
            not same_economy or not exact_skill and first != second
        )
    else:
        return None

    if partial and stage == status == "PARTIAL" and observed == "NONFINAL_NATIVE_DELTA":
        return stage
    return None
