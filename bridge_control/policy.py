"""Command risk tables and shared decision value types. No live gate state."""

from dataclasses import dataclass
from enum import Enum
from typing import Any, Dict, Optional, Set


class GovernanceState(str, Enum):
    AUTONOMOUS = "AUTONOMOUS"
    AWAITING_APPROVAL = "AWAITING_APPROVAL"
    SAFE_STOP = "SAFE_STOP"
    RECONCILIATION_REQUIRED = "RECONCILIATION_REQUIRED"


class EquipWriteCapabilityStatus(str, Enum):
    """Explicit client-server separation for equipment write recovery after compensation failures."""

    AVAILABLE = "AVAILABLE"
    SERVER_WRITE_BLOCKED = "SERVER_WRITE_BLOCKED"
    EVIDENCE_RECORDED_SERVER_UNVERIFIED = "EVIDENCE_RECORDED_SERVER_UNVERIFIED"
    EVIDENCE_RECORDED_SERVER_STILL_BLOCKED = "EVIDENCE_RECORDED_SERVER_STILL_BLOCKED"
    VERIFIED_RESTORED = "VERIFIED_RESTORED"


class ActionRiskTier(str, Enum):
    AUTO = "AUTO"
    CONFIRM = "CONFIRM"


class GovernanceStateError(RuntimeError):
    """Raised when an approval workflow operation is attempted in a locked protection state."""


# These retain their direct-client risk tier, but must never become MCP choices,
# even if a future snapshot advertises them as enabled.
INTERNAL_ACTION_TYPES = frozenset({
    "overworld_move",             # Legacy name for overworld_move_direction
    "camp_heal",                  # Legacy alias of camp_use_item
    "pre_run_toggle_difficulty",  # Legacy alias of pre_run_set_difficulty
    "pre_run_toggle_mode",        # Internal navigation back to mode_select
    "close_char_stat",            # Battle modal handoff
    "equip_reconcile_verify",     # Operator reconciliation only
})

# CheckGrant requires the player to load the save manually. Isolated direct
# tests still need the published slot payload and PlayAgent's slot guard.
DIRECT_TEST_ONLY_ACTION_TYPES = frozenset({"save_slot_select"})

NON_MCP_ACTION_TYPES = INTERNAL_ACTION_TYPES | DIRECT_TEST_ONLY_ACTION_TYPES

AUTO_ACTION_TYPES: Set[str] = {
    "play_card",
    "end_turn",
    "select_modal_skill",
    "wait_turn",
    "use_fixed_ability",
    "exchange_card",
    "use_battle_item",
    "overworld_move_direction",
    "overworld_move_tile",
    "overworld_teleport_tile",
    "overworld_open_map",
    "overworld_close_map",
    "overworld_map_fast_travel",
    "overworld_interact_nearby",
    "overworld_interact_tile",
    "overworld_next_stage",
    "overworld_open_boss_door",
    "use_inventory_item",
    "identify_item_select",
    "midas_scroll_select",
    "equip_inventory_item",
    "discard_inventory_item",
    "open_char_stat",
    "char_stat_select_char",
    "char_stat_set_fixed_skill",
    "char_stat_forget_skill",
    "char_stat_level_up",
    "char_stat_upgrade_mp",
    "char_stat_upgrade_draw",
    "char_stat_close",
    "gift_item_confirm",
    "reward_claim_all",
    "reward_claim_item",
    "reward_close",
    "store_open_buy",
    "store_show_identify",
    "store_show_shelf",
    "store_buy_item",
    "store_close",
    "relic_display_open",
    "relic_install",
    "relic_remove",
    "relic_display_close",
    "bloody_mist_continue",
    "camp_vending_open",
    "endgame_necklace_open",
    "camp_open",
    "camp_next_stage",
    "camp_use_item",
    "camp_item_select",
    "camp_recruit",
    "camp_recruit_select",
    "camp_enforce",
    "camp_anvil",
    "camp_anvil_stage",
    "camp_anvil_combine",
    "camp_leave",
    "field_event_choose",
    "field_event_reroll",
    "event_choose",
    "event_take_item",
    "event_stage_item",
    "event_close",
    "select_button_click",
    "world_select_skill",
    "world_select_item",
    "world_select_enforce",
    "world_cancel_ui",
    "dialogue_advance",
    "dialogue_skip",
    "dialogue_stop_skip",
    "dialogue_choose",
    "intro_continue",
    "title_open_saves",
    "title_start_game",
    "keep_playing_continue",
    "keep_playing_cancel",
    "ui_click_button",
    "ark_start_run",
    "field_interact_object",
    "mode_select",
    "pre_run_toggle_char",
    "pre_run_random_select",
    "pre_run_set_difficulty",
    "pre_run_start",
    "skin_skill_confirm",
    "skin_skill_select",
    "result_continue",
} | set(NON_MCP_ACTION_TYPES)

MCP_AUTO_ACTION_TYPES = frozenset(AUTO_ACTION_TYPES - NON_MCP_ACTION_TYPES)

CONFIRM_ACTION_TYPES: Set[str] = {
    "blood_mist_upgrade",
    "camp_blood_mist",
    "bloody_mist_apply",
    "camp_red_wilderness_open",
    "special_boss_challenge",
    "crimson_wilderness_commit",
    "white_graveyard_special",
    "true_ending_choice",
    "endgame_necklace_submit",
    "endgame_master_portal_enter",
    "endgame_ending_choose",
    "irreversible_high_risk",
}

BATTLE_ACTION_TYPES: Set[str] = {
    "play_card",
    "end_turn",
    "select_modal_skill",
    "wait_turn",
    "use_fixed_ability",
    "exchange_card",
    "use_battle_item",
}

APPROVAL_BOUND_FIELDS = (
    "commandType",
    "commandId",
    "timeoutMs",
    "expectedBattleId",
    "expectedSequence",
    "expectedStateHash",
    "payload",
)


@dataclass
class ApprovalBrief:
    action_type: str
    party_summary: str
    resources_summary: str
    route_summary: str
    prerequisites: str
    expected_reward: str
    expected_cost: str
    failure_risk: str
    knowledge_confidence: str
    recommendation: str


@dataclass
class ApprovalRecord:
    approval_id: str
    action_type: str
    command_id: Optional[str]
    timeout_ms: Optional[int]
    expected_battle_id: Optional[str]
    expected_sequence: Optional[int]
    expected_state_hash: Optional[str]
    bound_payload: Dict[str, Any]
    normalized_payload_hash: str
    normalized_request_hash: str
    observed_state_version: str
    created_at: float
    expires_at: float
    used: bool = False
    decision: str = "PENDING"
    brief: Optional[ApprovalBrief] = None


@dataclass
class GateDecision:
    allowed: bool
    state: GovernanceState
    risk_tier: ActionRiskTier
    reason: str
    error_code: Optional[str] = None
    approval_brief: Optional[ApprovalBrief] = None
    approval_id: Optional[str] = None
    lease_token: Optional[int] = None
