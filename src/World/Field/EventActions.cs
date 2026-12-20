using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using GameDataEditor;

namespace ChronoArkGameBridge
{
    internal sealed partial class WorldActionExecutor
    {
        private const int BlackMarketSkillCost = 3;

        // UseButton1/2 charge on skill selection. UseButton3 charges before opening UI_Enforce.
        // The native ButtonList index survives filtering of hidden buttons in the public view.
        internal static string BlackMarketBlockedReason(int nativeIndex, int soul)
        {
            int cost = nativeIndex == 0 || nativeIndex == 1 ? BlackMarketSkillCost : nativeIndex == 2 ? 1 : 0;
            return cost > 0 && soul < cost ? "INSUFFICIENT_SOULSTONES" : null;
        }

        private WorldTriggerResult ExecPublishedEventChoice(CommandRequest request, WorldSnapshotDto before, CommandPayload p)
        {
            if (!p.optionIndex.HasValue)
                return WorldTriggerResult.Reject(400, "MISSING_OPTION_INDEX", "payload.optionIndex is required.", before);
            int optionIndex = p.optionIndex.Value;
            EventOptionDto published = before.activeEvent != null
                ? before.activeEvent.optionDetails.Find(option => option.index == optionIndex) : null;
            if (published != null && !published.enabled && published.blockedReason != null)
                return RejectEventOption(before, published.blockedReason, published.goldCost);
            return ExecEventChoose(before, optionIndex, request.expectedStateHash);
        }

        // ==================== Events, Buttons & Out-of-Battle Modals ====================

        private WorldTriggerResult ExecFieldEventChoose(WorldSnapshotDto before, CommandPayload p)
        {
            FieldEventSelect ui = WorldStateReader.FindActive<FieldEventSelect>();
            if (ui == null || ui.Destoryed) return WorldTriggerResult.Reject(409, "FIELD_EVENT_SELECT_NOT_ACTIVE", "FieldEventSelect is not active.", before);
            if (!p.optionIndex.HasValue) return WorldTriggerResult.Reject(400, "MISSING_OPTION_INDEX", "payload.optionIndex is required.", before);

            FieldEventSelectButton[] btns = ui.Align != null
                ? ui.Align.GetComponentsInChildren<FieldEventSelectButton>(false)
                : ui.GetComponentsInChildren<FieldEventSelectButton>(false);
            var active = new List<FieldEventSelectButton>();
            for (int i = 0; i < btns.Length; i++)
            {
                if (btns[i] != null && btns[i].gameObject.activeInHierarchy) active.Add(btns[i]);
            }
            if (p.optionIndex.Value < 0 || p.optionIndex.Value >= active.Count)
            {
                return WorldTriggerResult.Reject(400, "INVALID_OPTION_INDEX", "Field event option index out of range.", before);
            }
            FieldEventSelectButton chosen = active[p.optionIndex.Value];
            string evKey = chosen.EventKey ?? ("option_" + p.optionIndex.Value);
            if (chosen.MainObject == null)
            {
                // Orphaned FieldEventSelect from a previous stage/object: close cleanly without throwing NRE.
                ui.Delete();
                return VerifyTransition(before, "field_event_stale_closed=" + evKey,
                    "STALE_FIELD_EVENT_CHOOSER_CLOSED", "FIELD_EVENT_STALE_CLOSE_UNVERIFIED",
                    "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest => !WindowActive(ui));
            }

            StageSystem stage = StageSystem.instance;
            HexMap map = stage != null ? stage.Map : null;
            TempSaveData run = PlayData.TSavedata;
            MapTile tile = ui.MainTile;
            EventObject original = tile != null ? tile.TileEventObject : null;
            chosen.OnPointerClick();
            string detail = "field_event=" + evKey;
            return VerifyTransition(before, detail, "FIELD_EVENT_SELECTION_OPENED", "FIELD_EVENT_CHOICE_UNVERIFIED",
                "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                {
                    var replacement = tile != null ? tile.TileEventObject : null;
                    var eventUi = WorldStateReader.FindActive<RandomEventUI>();
                    bool matchesSelection = replacement != null && !ReferenceEquals(replacement, original)
                        && eventUi != null && !eventUi.Destoryed && eventUi.MainEventData != null
                        && string.Equals(eventUi.MainEventData.Key, evKey, StringComparison.Ordinal)
                        && ReferenceEquals(eventUi.MainEventObject, replacement)
                        && stage != null && ReferenceEquals(StageSystem.instance, stage)
                        && map != null && ReferenceEquals(stage.Map, map)
                        && run != null && ReferenceEquals(PlayData.TSavedata, run);
                    return FieldEventChoiceObserved(latest, matchesSelection);
                });
        }

        internal static bool FieldEventChoiceObserved(WorldSnapshotDto latest, bool matchesSelection)
        {
            return matchesSelection && latest.sceneMode == "event"
                && latest.activeEvent != null && latest.fieldEventSelect == null;
        }

        internal static CustomSettleDecision EvaluateFieldEventChoice(
            WorldSnapshotDto latest, bool timedOut, bool matchesSelection, string detail)
        {
            if (latest != null && WorldStateReader.IsValidStateHash(latest.stateHash)
                && FieldEventChoiceObserved(latest, matchesSelection))
            {
                return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "FIELD_EVENT_CHOICE_COMPLETED",
                    "Opened the event panel bound to the selected field event.", detail,
                    "RandomEventUI", "FIELD_EVENT_SELECTION_OPENED");
            }

            return timedOut
                ? CustomSettleDecision.Unknown(500, "FIELD_EVENT_CHOICE_UNVERIFIED",
                    "Could not verify the event panel for the selected field event.",
                    "FIELD_EVENT_CHOICE_UNVERIFIED", detail)
                : CustomSettleDecision.Continue();
        }

        private WorldTriggerResult ExecFieldEventReroll(WorldSnapshotDto before)
        {
            FieldEventSelect ui = WorldStateReader.FindActive<FieldEventSelect>();
            if (ui == null) return WorldTriggerResult.Reject(409, "FIELD_EVENT_SELECT_NOT_ACTIVE", "FieldEventSelect is not active.", before);
            if (ui.RerollBtn == null || !ui.RerollBtn.activeInHierarchy) return WorldTriggerResult.Reject(409, "REROLL_UNAVAILABLE", "Reroll is not available.", before);
            var run = PlayData.TSavedata;
            if (run == null || !run.CanUseReRoll || ui.Align == null)
                return WorldTriggerResult.Reject(409, "REROLL_UNAVAILABLE", "The reroll source is unavailable.", before);
            int remaining = run.ReRollCount;
            var rows = ui.Align.GetComponentsInChildren<FieldEventSelectButton>(false);
            ui.Reroll();
            return VerifyTransition(before, "FieldEventSelect.Reroll", "FIELD_EVENT_REROLLED", "FIELD_EVENT_REROLL_UNVERIFIED",
                "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                {
                    if (!WindowActive(ui) || ui.Destoryed || ui.Align == null || latest.fieldEventSelect == null)
                        return false;
                    var currentRows = ui.Align.GetComponentsInChildren<FieldEventSelectButton>(false);
                    return FieldEventRerollObserved(ReferenceEquals(WorldStateReader.FindActive<FieldEventSelect>(), ui),
                        ReferenceEquals(PlayData.TSavedata, run), remaining, run.ReRollCount,
                        currentRows.Length > 0 && currentRows.All(row => ReferenceEquals(row.Main, ui) && !rows.Contains(row)));
                });
        }

        internal static bool FieldEventRerollObserved(bool sameChooser, bool sameRun, int beforeCount, int afterCount,
            bool rowsRebuilt)
        {
            return sameChooser && sameRun && rowsRebuilt && afterCount == beforeCount - 1;
        }

        private WorldTriggerResult ExecEventChoose(WorldSnapshotDto before, int optionIndex, string expectedStateHash)
        {
            RandomEventUI ui = WorldStateReader.FindActive<RandomEventUI>();
            if (ui == null || before.sceneMode != "event" || before.activeEvent == null)
                return WorldTriggerResult.Reject(409, "EVENT_NOT_ACTIVE", "RandomEventUI does not own the current decision.", before);

            var targetCallback = FieldItemEventActions.TargetCallback(ui);
            bool selectingTarget = before.activeEvent != null && before.activeEvent.selectingPartyTarget;
            if (selectingTarget || targetCallback != null)
            {
                var field = FieldSystem.instance;
                var party = PlayData.TSavedata != null ? PlayData.TSavedata.Party : null;
                var member = party != null && optionIndex >= 0 && optionIndex < party.Count ? party[optionIndex] : null;
                var window = FieldItemEventActions.CanTarget(targetCallback, member) ? FindMapItemTarget(field, member) : null;
                if (!selectingTarget || window == null || !string.Equals(expectedStateHash, before.stateHash, StringComparison.Ordinal) ||
                    !before.activeEvent.optionDetails.Exists(option => option.index == optionIndex && option.enabled))
                    return RejectEventOption(before, "EVENT_TARGET_UNAVAILABLE");
                return TriggerEventOption(before, optionIndex, () => field.Target(window),
                    () => WindowActive(ui) && !ui.Destoryed, () => FieldItemEventActions.TargetCallback(ui) != null,
                    WorldStateReader.ReadActiveEventOutcomeWindowIds());
            }

            var activeBtns = new List<Button>();
            if (ui.ButtonList != null)
            {
                for (int i = 0; i < ui.ButtonList.Count; i++)
                {
                    Button btn = ui.ButtonList[i];
                    if (btn != null && btn.gameObject.activeInHierarchy) activeBtns.Add(btn);
                }
            }
            if (optionIndex >= 0 && optionIndex < activeBtns.Count)
            {
                Button chosenBtn = activeBtns[optionIndex];
                if (!chosenBtn.isActiveAndEnabled || !chosenBtn.IsInteractable())
                {
                    return WorldTriggerResult.Reject(409, "OPTION_DISABLED", "Event option is not interactable.", before);
                }
                int? goldCost = WorldStateReader.ReadEventOptionGoldCost(ui, chosenBtn);
                if (goldCost.HasValue && PlayData.Gold < goldCost.Value)
                    return RejectEventOption(before, "INSUFFICIENT_GOLD", goldCost);
                string blocked = FieldItemEventActions.BlockedReason(ui, chosenBtn);
                if (blocked != null) return RejectEventOption(before, blocked);
                if ((ui.MainScript is RE_Holygrail && (chosenBtn == ui.ButtonList[0] || chosenBtn == ui.ButtonList[1])) ||
                    (ui.MainScript is RE_EnchantingTable && chosenBtn == ui.ButtonList[0]))
                    return ExecEquipmentEventOption(before, ui, chosenBtn, optionIndex);
                if (chosenBtn == ui.ButtonList[0] && ui.MainScript is RE_BlackSmith)
                    return ExecBlackSmithRefine(before, ui, chosenBtn, expectedStateHash);
                if (chosenBtn == ui.ButtonList[0] && ui.MainScript is RE_Midas)
                    return ExecMidasConvert(before, ui, chosenBtn, expectedStateHash);
                if (ui.MainScript is RE_KeyVending && chosenBtn == ui.ButtonList[0])
                    return ExecKeyVendingPurchase(before, ui, chosenBtn, expectedStateHash);
                if (ui.MainScript is RE_GoldenOven)
                    return ExecOvenChoice(before, ui, chosenBtn, expectedStateHash);
                TempSaveData run = PlayData.TSavedata;
                bool opensInquisitionDialogue = optionIndex == 0 && ui.MainScript is RE_TheInquisition &&
                    run != null && !run.BossClear && SaveManager.NowData != null &&
                    SaveManager.NowData.storydata.JohanQuestProgress == 1;
                EventObject source = opensInquisitionDialogue ? ui.MainEventObject : null;
                if (opensInquisitionDialogue && source == null)
                    return WorldTriggerResult.Reject(409, "EVENT_SOURCE_UNAVAILABLE",
                        "The story event is no longer bound to its map object.", before);
                if (opensInquisitionDialogue)
                {
                    chosenBtn.onClick.Invoke();
                    var result = VerifyTransition(before, "event_btn=" + optionIndex,
                        "EVENT_DIALOGUE_OPENED", "EVENT_DIALOGUE_UNVERIFIED", "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT",
                        latest => IsInquisitionDialogue(latest, before, ui, source, run),
                        new List<string> { "inquisition_dialogue_opened" });
                    result.settleThroughRequestTimeout = true;
                    return result;
                }
                return TriggerEventOption(before, optionIndex, () => chosenBtn.onClick.Invoke(),
                    () => WindowActive(ui) && !ui.Destoryed,
                    () => WindowActive(chosenBtn) && chosenBtn.interactable,
                    WorldStateReader.ReadActiveEventOutcomeWindowIds());
            }

            // Never fall back to ui.MainScript.UseButton1..4 when no visible button exists (prevents hidden bypass).
            return WorldTriggerResult.Reject(400, "INVALID_OPTION_INDEX", "Event option index out of range of visible buttons.", before);
        }

        private static WorldTriggerResult RejectEventOption(WorldSnapshotDto before, string reason, int? goldCost = null)
        {
            string message = reason == "INSUFFICIENT_GOLD" && goldCost.HasValue ? "The event option costs " + goldCost.Value + " gold." :
                reason == "INSUFFICIENT_SOULSTONES" ? "Not enough Soul Stones for this Black Market option." :
                reason == "EVENT_ITEM_REQUIRED" ? "Place an eligible item in the event slot first." :
                reason == "EVENT_ITEM_INELIGIBLE" ? "The item in the event slot is ineligible." :
                reason == "EVENT_ITEM_SLOT_UNAVAILABLE" ? "The event item slot is unavailable." :
                reason == "EVENT_KEY_REQUIRED" ? "This option requires a key from the backpack." :
                reason == "EVENT_BREAD_REQUIRED" ? "This option requires three bread from the backpack." :
                reason == "EVENT_TARGET_UNAVAILABLE" ? "Refresh the event and select an eligible party member." :
                reason == "EVENT_SKILLS_UNAVAILABLE" ? "This event has no skills to offer." :
                "The event option is blocked: " + reason + ".";
            return WorldTriggerResult.Reject(409, reason, message, before);
        }

        internal static WorldTriggerResult TriggerEventOption(WorldSnapshotDto before, int optionIndex,
            Action click, Func<bool> eventOpen, Func<bool> optionStillInteractable,
            HashSet<int> previousWindowIds = null)
        {
            click();
            var facts = new List<string> { "event_option_clicked:" + optionIndex };
            var result = VerifyTransition(before, "event_btn=" + optionIndex, "EVENT_OPTION_APPLIED",
                "EVENT_CHOICE_UNVERIFIED", "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                {
                    if (!EventOptionOutcomeObserved(before, latest, eventOpen(), optionStillInteractable(), previousWindowIds))
                        return false;
                    if (latest.eventOutcomeWindowInstanceId.HasValue)
                        facts.Add("event_window_opened:" + latest.activeUiType);
                    return true;
                },
                facts, new List<string> { "event_transition_unobserved" }, facts);
            result.settleThroughRequestTimeout = true;
            return result;
        }

        private static bool EventOptionOutcomeObserved(WorldSnapshotDto before, WorldSnapshotDto latest,
            bool eventOpen, bool optionStillInteractable, HashSet<int> previousWindowIds)
        {
            if (latest.sessionId != before.sessionId || latest.sequence <= before.sequence) return false;
            switch (latest.sceneMode)
            {
                case "enforce":
                case "enforce_complete":
                case "modal_popup":
                case "event_minigame":
                    return latest.eventOutcomeWindowInstanceId.HasValue &&
                        latest.eventOutcomeWindowInstanceId != before.eventOutcomeWindowInstanceId &&
                        (previousWindowIds == null || !previousWindowIds.Contains(latest.eventOutcomeWindowInstanceId.Value));
                case "reward": return latest.activeReward != null && latest.activeReward.Count > 0;
                case "select_item": return latest.selectItem != null && latest.selectItem.items.Count > 0;
                case "select_skill": return latest.selectSkill != null && latest.selectSkill.options.Count > 0;
                case "store": return latest.activeStore != null || latest.storeDetail != null;
                case "dialogue": return latest.dialogue != null;
                case "battle": return true;
                case "overworld": return !eventOpen && latest.overworld != null && latest.overworld.mapReady;
                case "event":
                    var previous = before.activeEvent;
                    var current = latest.activeEvent;
                    return current != null && previous != null &&
                        (!eventOpen || !optionStillInteractable || previous.description != current.description ||
                         previous.selectingPartyTarget != current.selectingPartyTarget ||
                         !previous.optionDetails.Select(EventOptionView).SequenceEqual(current.optionDetails.Select(EventOptionView)) ||
                         !previous.eventInventory.Select(EventItemView).SequenceEqual(current.eventInventory.Select(EventItemView)));
                default: return false;
            }
        }

        private static object EventOptionView(EventOptionDto option)
        {
            return Tuple.Create(option.index, option.text, option.tooltip, option.enabled, option.goldCost, option.blockedReason);
        }

        private static object EventItemView(WorldItemDto item)
        {
            return Tuple.Create(item.index, item.key, item.stackCount);
        }

        internal static bool OvenDeliveryMatches(bool golden, int breadBefore, int breadAfter,
            string rewardKey, int rewardCount)
        {
            if (breadBefore < 0 || breadAfter < 0 || string.IsNullOrEmpty(rewardKey)) return false;
            return golden
                ? breadBefore - breadAfter == 3 && rewardCount == 1 && rewardKey == GDEItemKeys.Item_Consume_GoldenBread
                : breadBefore == breadAfter && rewardCount == 2 && rewardKey == GDEItemKeys.Item_Consume_Bread;
        }

        private static WorldTriggerResult ExecOvenChoice(WorldSnapshotDto before, RandomEventUI ui,
            Button chosen, string expectedStateHash)
        {
            var run = PlayData.TSavedata;
            var bag = PartyInventory.InvenM;
            var script = ui.MainScript;
            var source = ui.MainEventObject;
            int index = ui.ButtonList.IndexOf(chosen);
            if (index < 0 || index > 1 || before.sceneMode != "event" || run == null || bag == null ||
                source == null || !WorldStateReader.IsValidStateHash(expectedStateHash) ||
                !string.Equals(before.stateHash, expectedStateHash, StringComparison.Ordinal) ||
                WorldStateReader.FindActive<RewardInven>() != null)
                return WorldTriggerResult.Reject(409, "OVEN_UNAVAILABLE", "Refresh the active oven before baking.", before);
            int bread = bag.FindItem(GDEItemKeys.Item_Consume_Bread);
            if (index == 1 && bread < 3) return RejectEventOption(before, "EVENT_BREAD_REQUIRED");
            try { chosen.onClick.Invoke(); }
            catch (Exception ex) { return CampCallFault(before, "OVEN_REWARD_UNVERIFIED", ex); }

            var opened = WorldStateReader.FindActive<RewardInven>();
            return VerifyTransition(before, "RE_GoldenOven.UseButton" + (index + 1), "OVEN_REWARD_READY",
                "OVEN_REWARD_UNVERIFIED", "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                {
                    if (latest.sessionId != before.sessionId || latest.sceneMode != "reward" || opened == null ||
                        !ReferenceEquals(opened, WorldStateReader.FindActive<RewardInven>()) ||
                        !ReferenceEquals(PlayData.TSavedata, run) || !ReferenceEquals(PartyInventory.InvenM, bag) ||
                        ui == null || source == null || !ReferenceEquals(ui.MainEventObject, source) ||
                        !ReferenceEquals(ui.MainScript, script)) return false;
                    var items = CampAnvilActions.ReadOutcomeItems(latest);
                    return items != null && items.Count == 1 && OvenDeliveryMatches(index == 1, bread,
                        bag.FindItem(GDEItemKeys.Item_Consume_Bread), items[0].itemkey, items[0].StackCount);
                }, new List<string> { index == 1 ? "three_bread_for_one_golden" : "two_bread_reward", "bound_oven_reward" });
        }

        private static WorldTriggerResult ExecKeyVendingPurchase(WorldSnapshotDto before, RandomEventUI ui,
            Button chosen, string expectedStateHash)
        {
            var run = PlayData.TSavedata;
            var script = ui.MainScript;
            var source = ui.MainEventObject;
            if (before.sceneMode != "event" || !WorldStateReader.IsValidStateHash(expectedStateHash) ||
                run == null || source == null || WorldStateReader.FindActive<RewardInven>() != null)
                return WorldTriggerResult.Reject(409, "KEY_VENDING_UNAVAILABLE",
                    "Bind the purchase to the active Key Trader and close other rewards first.", before);
            int gold = PlayData.Gold;
            try { chosen.onClick.Invoke(); }
            catch (Exception ex) { return CampCallFault(before, "KEY_VENDING_UNVERIFIED", ex); }

            var opened = WorldStateReader.FindActive<RewardInven>();
            return VerifyTransition(before, "RE_KeyVending.UseButton1", "KEY_VENDING_REWARD_READY",
                "KEY_VENDING_UNVERIFIED", "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                {
                    if (latest.sceneMode != "reward" || opened == null || !ReferenceEquals(opened, WorldStateReader.FindActive<RewardInven>()))
                        return false;
                    var items = CampAnvilActions.ReadOutcomeItems(latest);
                    return items != null && items.Count == 1 && CampActions.KeyVendingPurchaseObserved(gold, PlayData.Gold,
                        ReferenceEquals(PlayData.TSavedata, run) && source != null &&
                            ReferenceEquals(ui.MainEventObject, source) && ReferenceEquals(ui.MainScript, script),
                        items[0].itemkey, items[0].StackCount);
                }, new List<string> { "key_trader_gold_delta:-400", "one_key_in_bound_reward" });
        }

        private static bool IsInquisitionDialogue(WorldSnapshotDto latest, WorldSnapshotDto before,
            RandomEventUI eventUi, EventObject source, TempSaveData run)
        {
            if (source == null || eventUi == null || eventUi.Destoryed || !ReferenceEquals(eventUi.MainEventObject, source) ||
                !ReferenceEquals(PlayData.TSavedata, run) || !run.IsJohanQuest || !run.TheInquisition ||
                latest.sessionId != before.sessionId || latest.sceneMode != "dialogue" || latest.dialogue == null)
                return false;

            return IsJohanQuestDialogue(null);
        }

        private static bool IsJohanQuestDialogue(string treeName)
        {
            var dialogue = WorldStateReader.FindActiveDialogue();
            var conversation = dialogue != null ? dialogue._currentDialogue : null;
            return conversation != null && (conversation.name == "Dialogue_JohanQuest(Clone)" ||
                conversation.name == "Dialogue_JohanQuest") &&
                (treeName == null || (conversation.tree != null && conversation.tree.name == treeName));
        }

        internal static string PublicItemLabel(List<WorldItemDto> rows, int index, string key)
        {
            return !string.IsNullOrEmpty(key) && rows != null &&
                rows.Exists(row => row != null && row.index == index && row.identified && row.key == key)
                ? key : "unidentified";
        }

        private WorldTriggerResult ClaimSingleItem(WorldSnapshotDto before, InventoryManager source, int index,
            ItemBase item, string evidence, string error, Action nativeEventTake = null)
        {
            var bag = PartyInventory.InvenM;
            var run = PlayData.TSavedata;
            if (bag == null || bag.InventoryItems == null || run == null || string.IsNullOrEmpty(item.itemkey) ||
                item.StackCount <= 0 || source == bag)
                return WorldTriggerResult.Reject(409, "ITEM_DELIVERY_UNAVAILABLE", "Cannot bind the source item and party inventory.", before);
            if (BlockedByFullBag(bag.InventoryItems, item, false)) return InventoryFull(before);

            string key = item.itemkey;
            int quantity = item.StackCount;
            var manager = SaveManager.savemanager;
            var save = manager != null ? manager._NowData : null;
            if (key == GameDataEditor.GDEItemKeys.Item_Misc_TimeMoney && save == null)
                return WorldTriggerResult.Reject(409, "ITEM_DELIVERY_UNAVAILABLE", "Cannot verify time money delivery.", before);
            var visible = nativeEventTake != null ? before.activeEvent.eventInventory :
                before.rewardDetail != null ? before.rewardDetail.items : null;
            string label = PublicItemLabel(visible, index, key);
            int initial = DeliveryQuantity(key, bag, save);
            if (nativeEventTake != null) nativeEventTake();
            else if (bag.AddNewItem(item)) source.DelItem(index);
            return VerifyTransition(before, "Transfer " + label + " from slot " + index, evidence, error,
                "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                {
                    bool sourceRemoved = source != null && source.InventoryItems != null &&
                        index < source.InventoryItems.Count && source.InventoryItems[index] == null &&
                        !source.InventoryItems.Exists(remaining => ReferenceEquals(remaining, item));
                    return latest.sessionId == before.sessionId && ReferenceEquals(PlayData.TSavedata, run) &&
                        bag != null && bag.InventoryItems != null && ReferenceEquals(PartyInventory.InvenM, bag) &&
                        (key != GameDataEditor.GDEItemKeys.Item_Misc_TimeMoney ||
                         (manager != null && SaveManager.savemanager == manager && ReferenceEquals(manager._NowData, save))) &&
                        ItemTransferObserved(sourceRemoved, initial, DeliveryQuantity(key, bag, save), quantity);
                }, new List<string> { evidence, "source_slot_emptied:" + index, "delivered:" + label + "x" + quantity });
        }

        private static int DeliveryQuantity(string key, InventoryManager bag, NewSaveData save)
        {
            if (key == GameDataEditor.GDEItemKeys.Item_Misc_Gold) return PlayData.Gold;
            if (key == GameDataEditor.GDEItemKeys.Item_Misc_Soul) return PlayData.Soul;
            if (key == GameDataEditor.GDEItemKeys.Item_Misc_TimeMoney) return save.TimeMoney;
            return BagQuantity(key, bag);
        }

        private static int BagQuantity(string key, InventoryManager bag)
        {
            return bag.InventoryItems.Where(item => item != null && item.itemkey == key).Sum(item => item.StackCount);
        }

        internal static bool ItemTransferObserved(bool sourceRemoved, int initial, int current, int quantity)
        {
            return sourceRemoved && quantity > 0 && (long)current - initial == quantity;
        }

        private WorldTriggerResult ExecEventTakeItem(WorldSnapshotDto before, CommandPayload p)
        {
            RandomEventUI ui = WorldStateReader.FindActive<RandomEventUI>();
            if (ui == null || ui.MainInven == null || ui.MainInven.InventoryItems == null ||
                before.sceneMode != "event" || before.activeEvent == null)
            {
                return WorldTriggerResult.Reject(409, "EVENT_INVENTORY_NOT_ACTIVE", "RandomEventUI inventory is unavailable.", before);
            }
            if (!p.itemIndex.HasValue || p.itemIndex.Value < 0 || p.itemIndex.Value >= ui.MainInven.InventoryItems.Count)
            {
                return WorldTriggerResult.Reject(400, "INVALID_ITEM_INDEX", "Event inventory item index out of range.", before);
            }
            ItemBase item = ui.MainInven.InventoryItems[p.itemIndex.Value];
            if (item == null) return WorldTriggerResult.Reject(409, "EMPTY_EVENT_SLOT", "Event item slot is empty.", before);
            if (p.itemIndex.Value != 0 || before.activeEvent.canTakeItem != true ||
                !WorldStateReader.HasSingleBoundEventItem(before.activeEvent, item.itemkey) ||
                !ReferenceEquals(item, FieldItemEventActions.TakeableItem(ui)))
                return WorldTriggerResult.Reject(409, "EVENT_INVENTORY_NOT_ACTIVE", "The displayed event item cannot be taken.", before);
            return ClaimSingleItem(before, ui.MainInven, p.itemIndex.Value, item, "EVENT_ITEM_TAKEN",
                "EVENT_ITEM_TAKE_UNVERIFIED", () => ui.MoveItem(item));
        }

        private WorldTriggerResult ExecEventClose(WorldSnapshotDto before)
        {
            RandomEventUI ui = WorldStateReader.FindActive<RandomEventUI>();
            if (ui == null) return WorldTriggerResult.Reject(409, "EVENT_NOT_ACTIVE", "RandomEventUI is not active.", before);
            return TriggerEventClose(before, () =>
            {
                if (FieldItemEventActions.TargetCallback(ui) != null) FieldSystem.instance.Cancel();
                ui.Delete();
            }, () => WindowActive(ui) && !ui.Destoryed);
        }

        internal static WorldTriggerResult TriggerEventClose(WorldSnapshotDto before, Action close, Func<bool> eventOpen)
        {
            close();
            return VerifyTransition(before, "RandomEventUI.Delete", "EVENT_CLOSED", "EVENT_CLOSE_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE",
                latest => latest.sessionId == before.sessionId && !eventOpen() && latest.sceneMode != "event",
                new List<string> { "ui_closed:RandomEventUI" });
        }
    }
}
