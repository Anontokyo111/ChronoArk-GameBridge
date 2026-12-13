"""Canonical request hashes, state versions and immutable command records."""

import copy
from dataclasses import dataclass
import hashlib
import json
from typing import Any, Dict, Optional, Tuple


def normalize_payload_hash(payload: Optional[Dict[str, Any]]) -> str:
    canonical = json.dumps(
        payload if payload is not None else {},
        sort_keys=True,
        separators=(",", ":"),
        ensure_ascii=False,
    )
    return hashlib.sha256(canonical.encode("utf-8")).hexdigest()


def make_state_version(
    battle_id: Optional[str],
    sequence: Optional[int],
    state_hash: Optional[str],
) -> str:
    b = "" if battle_id is None else str(battle_id)
    s = "" if sequence is None else str(sequence)
    h = "" if state_hash is None else str(state_hash)
    return f"{b}:{s}:{h}"


def _world_version_sequence(version: Optional[str]) -> Optional[int]:
    if type(version) is not str:
        return None
    scope, _, rest = version.partition(":")
    seq, _, state_hash = rest.partition(":")
    if (scope not in ("", "world") or not seq.isascii() or not seq.isdecimal()
            or not state_hash.strip() or state_hash.strip().lower() == "hash_err"
            or ":" in state_hash):
        return None
    try:
        return int(seq)
    except ValueError:
        return None


@dataclass(frozen=True)
class AuthorizedRequest:
    action_type: str
    command_id: Optional[str]
    timeout_ms: Optional[int]
    expected_battle_id: Optional[str]
    expected_sequence: Optional[int]
    expected_state_hash: Optional[str]
    payload: Dict[str, Any]
    derived_state_version: str
    normalized_payload_hash: str
    normalized_request_hash: str


def build_authorized_request(
    action_type: str,
    expected_battle_id: Optional[str] = None,
    expected_sequence: Optional[int] = None,
    expected_state_hash: Optional[str] = None,
    payload: Optional[Dict[str, Any]] = None,
    command_id: Optional[str] = None,
    timeout_ms: Optional[int] = None,
) -> AuthorizedRequest:
    frozen_payload = copy.deepcopy(payload) if payload is not None else {}
    derived_sv = make_state_version(expected_battle_id, expected_sequence, expected_state_hash)
    payload_hash = normalize_payload_hash(frozen_payload)
    canonical_req = json.dumps(
        {
            "commandType": action_type,
            "commandId": command_id,
            "timeoutMs": timeout_ms,
            "expectedBattleId": expected_battle_id,
            "expectedSequence": expected_sequence,
            "expectedStateHash": expected_state_hash,
            "payload": frozen_payload,
        },
        sort_keys=True,
        separators=(",", ":"),
        ensure_ascii=False,
    )
    req_hash = hashlib.sha256(canonical_req.encode("utf-8")).hexdigest()
    return AuthorizedRequest(
        action_type=action_type,
        command_id=command_id,
        timeout_ms=timeout_ms,
        expected_battle_id=expected_battle_id,
        expected_sequence=expected_sequence,
        expected_state_hash=expected_state_hash,
        payload=frozen_payload,
        derived_state_version=derived_sv,
        normalized_payload_hash=payload_hash,
        normalized_request_hash=req_hash,
    )


@dataclass(frozen=True)
class PendingUnknownCommand:
    command_id: str
    expected_battle_id: Optional[str]
    reconciliation_epoch: int
    reason: str
    command_type: Optional[str] = None
    draw_binding: Optional[Tuple[str, ...]] = None
    draw_purchase_id: Optional[str] = None
    submitted_state_version: Optional[str] = None
    payload_hash: Optional[str] = None
    request_fingerprint: Optional[str] = None
    modal_session_id: Optional[str] = None
    session_id: Optional[str] = None
    grant_slot: Optional[str] = None


@dataclass(frozen=True)
class InFlightCommand:
    """Single-writer lease for the one active outbound command (I-02)."""

    command_id: str
    expected_battle_id: Optional[str]
    action_type: str
    issued_epoch: int
    lease_token: int = 0
    submitted_state_version: Optional[str] = None
    payload_hash: Optional[str] = None
    request_fingerprint: Optional[str] = None
    modal_session_id: Optional[str] = None
    session_id: Optional[str] = None
