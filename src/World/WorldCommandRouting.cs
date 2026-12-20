using System;
using System.Collections.Generic;
using System.Threading;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        // A world lease stays bound through native completion, even after HTTP timeout.
        private CommandExecutor.CommandLease boundLease;

        internal void BindLease(CommandExecutor.CommandLease lease)
        {
            if (Interlocked.CompareExchange(ref boundLease, lease, null) != null)
                throw new InvalidOperationException("World command already active.");
        }

        internal void UnbindLease(CommandExecutor.CommandLease lease)
        {
            Interlocked.CompareExchange(ref boundLease, null, lease);
        }

        private Func<string> WorldPermission(CommandRequest request)
        {
            var lease = Volatile.Read(ref boundLease);
            if (lease != null)
            {
                if (!ReferenceEquals(lease.Request, request)) return () => "PLAYER_GRANT_REQUIRED";
                return lease.WriteDenial;
            }
            var grant = request.CheckGrant;
            return () => grant == null || grant() ? null : "PLAYER_GRANT_REQUIRED";
        }

        private static WorldTriggerResult CheckWorldWrite(Func<string> permission, WorldSnapshotDto before)
        {
            string denial = permission();
            if (denial == null) return null;
            return denial == "HUMAN_CONTROL"
                ? WorldTriggerResult.Reject(409, denial, "Player took control. Discard this intent.", before)
                : WorldTriggerResult.Reject(403, denial, "Load the intended save manually and grant control.", before);
        }

        private WorldTriggerResult ValidateAndTriggerOnMainThread(CommandRequest request)
        {
            return ValidateAndTriggerOnMainThread(request, captureWorldOnMainThread != null ? captureWorldOnMainThread() : null);
        }

        private WorldTriggerResult ValidateAndTriggerOnMainThread(CommandRequest request, WorldSnapshotDto before)
        {
            var permission = WorldPermission(request);
            var denied = CheckWorldWrite(permission, before);
            if (denied != null) return denied;
            var lease = Volatile.Read(ref boundLease);
            if (request.commandType == "save_slot_select" && (request.CheckGrant != null || lease != null && lease.HasGrantCheck))
                return WorldTriggerResult.Reject(403, "PLAYER_GRANT_REQUIRED", "Load the intended save manually and grant control.", before);
            // Fail-Closed stateHash validation: NEVER treat null snapshot, "hash_err", or empty stateHash
            // as valid or equal across consecutive snapshots. Reject BEFORE invoking any native write method.
            if (before == null || !WorldStateReader.IsValidStateHash(before.stateHash))
            {
                return WorldTriggerResult.Reject(409, request.commandType == GiftItemActions.Confirm ? "GIFT_WINDOW_NOT_READY" : "STATE_HASH_INVALID",
                    "Current world snapshot is unavailable or stateHash is invalid ('" + (before != null ? (before.stateHash ?? "null") : "null_snapshot") + "'); refusing write before native invocation.",
                    before);
            }
            if (before.unreadableDecisionReason == WorldStateReader.PartyRefreshPending)
                return WorldTriggerResult.Reject(409, WorldStateReader.PartyRefreshPending,
                    "Wait for the native party refresh and observe again.", before);
            if ((request.commandType == "use_inventory_item" || EndgameTrueEndingActions.IsCommand(request.commandType)) &&
                !WorldStateReader.IsValidStateHash(request.expectedStateHash))
                return WorldTriggerResult.Reject(409, "STATE_HASH_REQUIRED", "Bind this action to a current world snapshot.", before);
            if (before.giftItemWindow != null && request.commandType != GiftItemActions.Confirm)
                return WorldTriggerResult.Reject(409, "GIFT_WINDOW_NOT_READY", "Gift window owns input.", before);
            if (request.commandType == GiftItemActions.Confirm && (before.giftItemWindow == null || !before.giftItemWindow.canConfirm))
                return WorldTriggerResult.Reject(409, "GIFT_WINDOW_NOT_READY", "Gift window is not ready.", before);
            WorldTriggerResult drawGuard = GuardDraw(request, before);
            if (drawGuard != null) return drawGuard;

            if (request.commandType == GiftItemActions.Confirm && request.expectedStateHash != before.stateHash)
                return WorldTriggerResult.Reject(409, "GIFT_WINDOW_NOT_READY", "Gift snapshot binding changed.", before);
            if (!string.IsNullOrEmpty(request.expectedStateHash))
            {
                if (!WorldStateReader.IsValidStateHash(request.expectedStateHash))
                {
                    return WorldTriggerResult.Reject(409, "STATE_HASH_INVALID",
                        "Requested expectedStateHash is invalid ('" + request.expectedStateHash + "'); refusing write before native invocation.",
                        before);
                }
                if (before == null)
                {
                    return WorldTriggerResult.Reject(409, "STATE_HASH_INVALID",
                        "Current world snapshot is unavailable to validate expectedStateHash.",
                        null);
                }
                if (!string.Equals(request.expectedStateHash, before.stateHash, StringComparison.Ordinal))
                {
                    return WorldTriggerResult.Reject(409, "STALE_STATE",
                        "Expected world stateHash=" + request.expectedStateHash + " but current is " + before.stateHash + ".",
                        before);
                }
            }

            string cmd = request.commandType;
            CommandPayload p = request.payload ?? new CommandPayload();

            if (before.sceneMode == "select_skill" &&
                (cmd == "world_cancel_ui" || cmd == "world_select_skill" && !HasDrawSelectionFields(p)) &&
                (before.decisionReadiness == "UNREADABLE_DECISION" || !WorldStateReader.CompleteSkillOptions(before.selectSkill)))
                return WorldTriggerResult.Reject(409, "STALE_MODAL_STATE", "Skill selection is incomplete.", before);

            if (before.rewardDetail != null && before.rewardDetail.confirmOnly == true &&
                !CanConfirmCredit(before, request))
                return WorldTriggerResult.Reject(409, "CREDIT_CONFIRM_REQUIRED",
                    "Confirm the active credit reward using the current world state hash.", before);
            if ((cmd == "reward_claim_all" || cmd == "reward_close" ||
                cmd == "reward_claim_item") && before.sceneMode != "reward")
                return WorldTriggerResult.Reject(409, "REWARD_NOT_ACTIVE", "The reward window does not own input.", before);

            if (before.sceneMode == "reward" && before.rewardDetail != null && before.rewardDetail.cancelConfirmOpen)
            {
                if (!CanResolveRewardCancel(before, request))
                    return WorldTriggerResult.Reject(409, "REWARD_CONFIRM_REQUIRED",
                        "Choose a current confirmation action before changing rewards.", before);
                return CheckWorldWrite(permission, before) ?? ExecRewardClose(before, cmd == "reward_close");
            }
            if (cmd == "reward_close" && !string.IsNullOrEmpty(p.mode))
                return WorldTriggerResult.Reject(409, "REWARD_CONFIRM_NOT_ACTIVE", "No active reward confirmation.", before);

            if ((cmd == "char_stat_upgrade_mp" || cmd == "char_stat_level_up" || cmd == "equip_inventory_item")
                && string.IsNullOrEmpty(request.expectedStateHash)
                && request.expectedSequence.HasValue && request.expectedSequence.Value != before.sequence)
                return WorldTriggerResult.Reject(409, "STALE_STATE", "Expected party snapshot is stale. Refresh and bind expectedStateHash.", before);

            if (WorldStateReader.IsPopupSnapshot(before, typeof(PassiveUnlock).Name))
                return cmd == "world_cancel_ui" && !string.IsNullOrEmpty(request.expectedStateHash)
                    ? CheckWorldWrite(permission, before) ?? ExecDismissPassiveUnlock(before)
                    : WorldTriggerResult.Reject(409, "PASSIVE_UNLOCK_PENDING",
                        "Confirm the passive unlock using the current popup state hash.", before);

            if ((before.sceneMode == "use_necklace" && cmd != EndgameTrueEndingActions.NecklaceSubmit &&
                    cmd != "world_cancel_ui") || (before.endingChoice != null && cmd != EndgameTrueEndingActions.EndingChoose) ||
                before.sceneMode == "ending_credits")
                return WorldTriggerResult.Reject(409, "ENDGAME_SURFACE_OWNS_INPUT", "The ending surface owns input.", before);

            WorldRoute route = FindRoute(cmd);
            if (route == null)
                return WorldTriggerResult.Reject(400, "UNSUPPORTED_COMMAND_TYPE", "Unknown world command: " + cmd, before);
            denied = CheckWorldWrite(permission, before);
            if (denied != null) return denied;

            // StartCoroutine runs synchronously up to the first yield. Install the check
            // before any of the field, Ark or directional walk constructors can run.
            var previous = LocomotionJob.StartPermission;
            LocomotionJob.StartPermission = permission;
            try
            {
                return route.Trigger(this, request, before, p);
            }
            finally { LocomotionJob.StartPermission = previous; }
        }

        // Only the gate above may dispatch a route. The delegates never capture a Unity object.
        private delegate WorldTriggerResult WorldHandler(WorldActionExecutor executor,
            CommandRequest request, WorldSnapshotDto before, CommandPayload payload);

        private enum FrameMode
        {
            Direct,
            WhenAvailable,
            Required
        }

        private sealed class WorldRoute
        {
            internal readonly FrameMode Frames;
            internal readonly WorldHandler Trigger;
            internal readonly int DefaultTimeoutMs;
            internal readonly bool WaitForLoad;

            internal WorldRoute(FrameMode frames, WorldHandler trigger,
                int defaultTimeoutMs = DefaultWorldTimeoutMs, bool waitForLoad = false)
            {
                Frames = frames;
                Trigger = trigger;
                DefaultTimeoutMs = defaultTimeoutMs;
                WaitForLoad = waitForLoad;
            }
        }

        internal static int WorldTimeout(int? requested, int routeDefault)
        {
            return requested.HasValue ? Math.Max(300, Math.Min(Math.Max(SceneLoadTimeoutMs, routeDefault), requested.Value))
                : routeDefault;
        }

        private static WorldRoute FindRoute(string command)
        {
            WorldRoute route;
            return command != null && Routes.TryGetValue(command, out route) ? route : null;
        }

        internal static IEnumerable<string> SupportedWorldCommands
        {
            get { return Routes.Keys; }
        }

        internal static bool IsWorldCommand(string commandType)
        {
            return FindRoute(commandType) != null;
        }

        internal static bool UsesFrameSettlement(string command)
        {
            WorldRoute route = FindRoute(command);
            return route != null ? route.Frames != FrameMode.Direct
                : command != null && command.StartsWith("char_stat_", StringComparison.Ordinal);
        }

        // A load timeout and waiting through the load are independent native behaviors.
        private static readonly Dictionary<string, WorldRoute> Routes =
            new Dictionary<string, WorldRoute>(StringComparer.Ordinal)
        {
            { EndgameTrueEndingActions.NecklaceOpen, new WorldRoute(FrameMode.Required,
                (executor, request, before, p) => executor.ExecEndgameFieldAction(before, request.commandType)) },
            { EndgameTrueEndingActions.PortalEnter, new WorldRoute(FrameMode.Required,
                (executor, request, before, p) => executor.ExecPortalEntry(before, p, request.commandType), SceneLoadTimeoutMs) },
            { EndgameTrueEndingActions.NecklaceSubmit, new WorldRoute(FrameMode.Required,
                (executor, request, before, p) => ExecNecklaceSubmit(before, p)) },
            { EndgameTrueEndingActions.EndingChoose, new WorldRoute(FrameMode.Required,
                (executor, request, before, p) => ExecEndingChoose(before, p)) },
            { GiftItemActions.Confirm, new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ClaimGift(before, request)) },

            { "dialogue_advance", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecDialogueAdvance(before), 10000) },
            { "dialogue_skip", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecDialogueSkip(before, true)) },
            { "dialogue_stop_skip", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecDialogueSkip(before, false)) },
            { "dialogue_choose", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecDialogueChoose(before, p)) },
            { "result_continue", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecResultContinue(before), StartupTimeoutMs, waitForLoad: true) },

            { "intro_continue", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecIntroContinue(before), StartupTimeoutMs, waitForLoad: true) },
            { "title_open_saves", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecTitleOpenSaves(before)) },
            { "title_start_game", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecTitleStartGame(before), StartupTimeoutMs, waitForLoad: true) },
            { "keep_playing_continue", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecKeepPlaying(before, cont: true), 25000, waitForLoad: true) },
            { "keep_playing_cancel", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecKeepPlaying(before, cont: false)) },
            { "save_slot_select", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecSaveSlotSelect(before, p), StartupTimeoutMs, waitForLoad: true) },
            { "ui_click_button", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecUiClickButton(before, p)) },
            { "ark_start_run", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecArkStartRun(before)) },
            { "field_interact_object", new WorldRoute(FrameMode.Required,
                (executor, request, before, p) => executor.ExecFieldInteractObject(before, p)) },
            { "mode_select", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecModeSelect(before, p)) },
            { "pre_run_toggle_char", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecPreRunToggleChar(before, p)) },
            { "pre_run_random_select", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecPreRunRandomSelect(before)) },
            { "pre_run_set_difficulty", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => p.difficulty == "normal" || p.difficulty == "expert"
                    ? executor.ExecPreRunToggleDifficulty(before, p.difficulty)
                    : WorldTriggerResult.Reject(400, "INVALID_DIFFICULTY", "Expected normal or expert.", before)) },
            { "pre_run_toggle_difficulty", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecPreRunToggleDifficulty(before)) },
            { "pre_run_toggle_mode", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecPreRunToggleMode(before)) },
            { "pre_run_start", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecPreRunStart(before)) },
            { "skin_skill_confirm", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecSkinSkillConfirm(before)) },
            { "skin_skill_select", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecStarterSkillSelect(before, p)) },

            { "overworld_move_direction", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecOverworldMoveDirection(before, p)) },
            { "overworld_move_tile", new WorldRoute(FrameMode.Required,
                (executor, request, before, p) => executor.ExecOverworldMoveOrInteract(before, p, interact: false)) },
            { "overworld_teleport_tile", new WorldRoute(FrameMode.Required,
                (executor, request, before, p) => executor.ExecOverworldTeleportTile(before, p)) },
            { "overworld_open_map", new WorldRoute(FrameMode.Required,
                (executor, request, before, p) => executor.ExecFullMap(before, true)) },
            { "overworld_close_map", new WorldRoute(FrameMode.Required,
                (executor, request, before, p) => executor.ExecFullMap(before, false)) },
            { "overworld_map_fast_travel", new WorldRoute(FrameMode.Required,
                (executor, request, before, p) => executor.ExecMapFastTravel(before, p)) },
            { "overworld_interact_nearby", new WorldRoute(FrameMode.Required,
                (executor, request, before, p) => executor.ExecOverworldInteractNearby(before)) },
            { "overworld_interact_tile", new WorldRoute(FrameMode.Required,
                (executor, request, before, p) => executor.ExecInteractTile(before, p)) },
            { "overworld_next_stage", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecOverworldNextStage(before), SceneLoadTimeoutMs, waitForLoad: true) },
            { "overworld_open_boss_door", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecOpenClearedBossDoor(before), StartupTimeoutMs, waitForLoad: true) },

            { "use_inventory_item", new WorldRoute(FrameMode.Required,
                (executor, request, before, p) => executor.ExecUseInventoryItem(before, p)) },
            { ItemIdentificationActions.Select, new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecIdentifyItem(before, p, request.expectedStateHash)) },
            { CampItemActions.Select, new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => CampItemActions.Execute(before, p, request.expectedStateHash)) },
            { MidasScrollActions.Select, new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => MidasScrollActions.Execute(before, p, request.expectedStateHash)) },
            { "equip_inventory_item", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecEquipInventoryItem(before, p, ReadFieldInput())) },
            { "equip_reconcile_verify", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecEquipReconcileVerify(before, p)) },
            { "discard_inventory_item", new WorldRoute(FrameMode.Required,
                (executor, request, before, p) => executor.ExecDiscardInventoryItem(before, p)) },

            { "open_char_stat", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecOpenCharStat(before)) },
            { "char_stat_select_char", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecCharStatSelectChar(before, p)) },
            { SetFixedSkillCommand, new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecCharStatEditSkill(request, before, p, forget: false)) },
            { ForgetSkillCommand, new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecCharStatEditSkill(request, before, p, forget: true)) },
            { "char_stat_level_up", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecCharStatLevelUp(before, p, request.commandId)) },
            { "char_stat_upgrade_mp", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecCharStatUpgradeMp(before, p)) },
            { "char_stat_upgrade_draw", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.PurchaseDraw(request, before)) },
            { "char_stat_close", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecCharStatClose(before, request)) },
            { "close_char_stat", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecCharStatClose(before, request)) },

            { "reward_claim_all", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecRewardClaimAll(before)) },
            { "reward_claim_item", new WorldRoute(FrameMode.Required,
                (executor, request, before, p) => executor.ExecRewardClaimItem(before, p)) },
            { "reward_close", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecRewardClose(before)) },
            { "store_open_buy", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecStoreOpenBuy(before)) },
            { "store_show_identify", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecStoreShowTab(before, identify: true)) },
            { "store_show_shelf", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecStoreShowTab(before, identify: false)) },
            { "store_buy_item", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecStoreBuyItem(before, p)) },
            { "store_close", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecStoreClose(before)) },

            { "relic_display_open", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecRelicDisplayOpen(before)) },
            { "relic_install", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecRelicTransfer(request, before, p, install: true)) },
            { "relic_remove", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecRelicTransfer(request, before, p, install: false)) },
            { "relic_display_close", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecRelicDisplayClose(before)) },

            { "camp_open", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecCampOpen(before), StartupTimeoutMs, waitForLoad: true) },
            { "camp_next_stage", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecCampNextStage(before), SceneLoadTimeoutMs, waitForLoad: true) },
            { "camp_use_item", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecCampFacility(before, "use_camp_item")) },
            { "camp_heal", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecCampFacility(before, "heal")) },
            { "camp_recruit", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecCampFacility(before, "recruit")) },
            { "camp_enforce", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecCampFacility(before, "enforce")) },
            { "camp_anvil", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecCampFacility(before, "anvil")) },
            { "camp_anvil_stage", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecCampAnvilMaterials(request, before)) },
            { "camp_anvil_combine", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecCampAnvilMaterials(request, before)) },
            { "camp_blood_mist", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecCampFacility(before, "blood_mist")) },
            { "bloody_mist_apply", new WorldRoute(FrameMode.Required,
                (executor, request, before, p) => executor.ExecBloodyMistApply(request, before)) },
            { "bloody_mist_continue", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecBloodyMistContinue(request, before)) },
            { "camp_red_wilderness_open", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecRedWildernessOpen(request, before), SceneLoadTimeoutMs) },
            { "camp_vending_open", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecCampVendingOpen(request, before)) },
            { "camp_leave", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecCampFacility(before, "leave"), StartupTimeoutMs, waitForLoad: true) },
            { "camp_recruit_select", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecCampRecruitSelect(before, p), StartupTimeoutMs, waitForLoad: true) },

            { "field_event_choose", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecFieldEventChoose(before, p)) },
            { "field_event_reroll", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecFieldEventReroll(before)) },
            { "event_choose", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecPublishedEventChoice(request, before, p)) },
            { "event_stage_item", new WorldRoute(FrameMode.Direct,
                (executor, request, before, p) => executor.ExecEventStageItem(before, p, request.expectedStateHash)) },
            { "event_take_item", new WorldRoute(FrameMode.Required,
                (executor, request, before, p) => executor.ExecEventTakeItem(before, p)) },
            { "event_close", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecEventClose(before)) },

            { "select_button_click", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecSelectButtonClick(before, p)) },
            { "world_select_skill", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecSkillSelection(request, before, p)) },
            { "world_select_item", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecWorldSelectItem(before, p, request.expectedStateHash)) },
            { "world_select_enforce", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecWorldSelectEnforce(before, p)) },
            { "world_cancel_ui", new WorldRoute(FrameMode.WhenAvailable,
                (executor, request, before, p) => executor.ExecWorldCancelUi(before)) },
        };
    }
}
