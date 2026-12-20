using System;
using System.Collections.Generic;
using GameDataEditor;
using UnityEngine.UI;

namespace ChronoArkGameBridge
{
    internal static class FieldItemEventActions
    {
        internal static FieldSystem.FieldTargetClickDel TargetCallback(RandomEventUI ui)
        {
            var field = FieldSystem.instance;
            if (ui == null || ui.MainScript == null || field == null || !field.TargetSelecting ||
                field.FieldTarget || field.Usingitem != null || field.UseingItemObject != null ||
                field.TopWindow == null || !field.TopWindow.activeInHierarchy) return null;
            var callback = field.ClickDelegate;
            return callback != null && ReferenceEquals(callback.Target, ui.MainScript) &&
                callback.GetInvocationList().Length == 1 ? callback : null;
        }

        internal static bool CanTarget(FieldSystem.FieldTargetClickDel callback, Character target)
        {
            if (callback == null || target == null) return false;
            var bloodKey = callback.Target as RE_BloodKey;
            if (bloodKey != null) return target.Hp > bloodKey.eachHp;
            if (callback.Target is RE_Medicaltent)
                return target.Incapacitated == (callback.Method.Name == "FieldTargetClickDel");
            return callback.Target is RE_EatingKnowledge && !target.Incapacitated;
        }

        private static bool HasPartyTarget(Func<Character, bool> eligible)
        {
            var run = PlayData.TSavedata;
            return run != null && run.Party != null && run.Party.Exists(member => member != null && eligible(member));
        }

        internal static bool UsesInputSlot(RandomEventUI ui)
        {
            return ui != null && (NeedsStagedItem(ui.MainScript, 0) || NeedsStagedItem(ui.MainScript, 1));
        }

        internal static InventoryManager VisibleSlot(RandomEventUI ui)
        {
            if (!UsesInputSlot(ui) || !ReferenceEquals(ui.MainScript.MyUI, ui) ||
                !ReferenceEquals(ui.MainScript.MyInven, ui.MainInven) || ui.Content_Inventory == null ||
                !ui.Content_Inventory.activeInHierarchy) return null;

            InventoryManager slot = ui.MainInven;
            if (slot == null || !slot.isActiveAndEnabled || slot.NoSlot || slot.ItemView ||
                slot.InventoryItems == null || slot.InventoryItems.Count != 1 || slot.Align == null ||
                slot.Align.transform.childCount == 0 || !slot.Align.transform.GetChild(0).gameObject.activeInHierarchy)
                return null;
            return slot;
        }

        // RandomEventUI.MoveItem takes the entire event inventory when slot zero
        // is occupied. Do not offer a single-item command for a multi-item transfer,
        // an illustration of a future reward, or an item committed to the vault.
        internal static ItemBase TakeableItem(RandomEventUI ui)
        {
            if (ui == null || ui.Destoryed || ui.MainScript == null || ui.MainEventData == null ||
                !ReferenceEquals(ui.MainScript.MyUI, ui) || !ReferenceEquals(ui.MainScript.MyInven, ui.MainInven) ||
                ui.Content_Inventory == null || !ui.Content_Inventory.activeInHierarchy ||
                ui.MainEventData.UseItemSlot <= 0 || ui.MainScript is RE_GoldenOven ||
                TargetCallback(ui) != null) return null;
            var slot = ui.MainInven;
            if (slot == null || !slot.isActiveAndEnabled || slot.Align == null || slot.Align.transform.childCount == 0 ||
                !slot.Align.transform.GetChild(0).gameObject.activeInHierarchy) return null;
            var items = slot.InventoryItems;
            if (items == null || items.Count == 0 || items[0] == null || !ReferenceEquals(items[0].MyManager, slot))
                return null;
            int occupied = 0;
            foreach (var item in items) if (item != null) occupied++;
            return AllowsSingleTake(ui.MainEventData.ItemSlotView, slot.ItemView, slot.NoSlot, occupied) ? items[0] : null;
        }

        internal static bool AllowsSingleTake(bool displayOnly, bool itemView, bool noSlot, int occupied)
        {
            return !displayOnly && !itemView && !noSlot && occupied == 1;
        }

        internal static bool CanConvert(ItemBase item)
        {
            if (item == null || item.UnChangeable) return false;
            if (item.itemkey == GDEItemKeys.Item_Active_LucysNecklace ||
                item.itemkey == GDEItemKeys.Item_Active_LucysNecklace2 ||
                item.itemkey == GDEItemKeys.Item_Active_LucysNecklace3 ||
                item.itemkey == GDEItemKeys.Item_Active_LucysNecklace4) return false;
            Item_Active active = item as Item_Active;
            return (active == null || (active.Data != null && !active.Data.Special)) && item.Price() > 0;
        }

        internal static bool CanRefine(ItemBase item)
        {
            return (item is Item_Equip || item is Item_Passive) && !item.UnChangeable;
        }

        private static bool Eligible(RandomEventBaseScript script, ItemBase item)
        {
            if (script is RE_BlackSmith) return CanRefine(item);
            if (script is RE_BigJar) return CanFeedJar(item);
            if (script is RE_Midas) return CanConvert(item);
            if (script is RE_EatingKnowledge) return item is Item_Scroll;
            if (script is RE_MagicShow) return item is Item_Passive;
            var equip = item as Item_Equip;
            if (script is RE_Devilsbeacon) return equip != null && equip.ItemClassNum >= 2;
            if (script is RE_Holygrail || script is RE_EnchantingTable)
            {
                // The tooltip exposes grade by color, and gates modifier details on identification.
                return equip != null && (!(script is RE_Holygrail) || equip.ItemClassNum <= 3) &&
                    (!WorldStateReader.EquipmentModifiersIdentified(equip, PlayData.TSavedata) ||
                        NativeEquipmentRuleMatches(script, equip));
            }
            if (script is RE_Invertedcross) return equip != null;
            if (script is RE_TimeVault)
            {
                var active = item as Item_Active;
                return item.itemkey != GDEItemKeys.Item_Misc_RWEnterItem &&
                    (equip != null || item is Item_Passive || (active != null && active.Data != null && !active.Data.Special));
            }
            return false;
        }

        internal static bool NativeEquipmentRuleMatches(RandomEventBaseScript script, Item_Equip equip)
        {
            return script is RE_Holygrail ? equip.ItemClassNum <= 3 && equip.IsCurse :
                equip.Enchant == null || !equip.Enchant.CurseEnchant;
        }

        private static bool CanFeedJar(ItemBase item)
        {
            return item is Item_Potions || item is Item_Passive ||
                (item != null && item.itemkey == GDEItemKeys.Item_Misc_Item_Key);
        }

        // Native button indices (UseButton1..4), before the reader filters hidden buttons.
        private static bool NeedsStagedItem(RandomEventBaseScript script, int index)
        {
            if (index < 0) return false;
            // Eating Knowledge checks the scroll on the target flow opened by UseButton2.
            if (script is RE_EatingKnowledge) return index == 1;
            if (script is RE_MagicShow) return index < 4;
            if (script is RE_Devilsbeacon || script is RE_Holygrail) return index < 2;
            return index == 0 && (script is RE_BigJar || script is RE_Midas || script is RE_BlackSmith ||
                script is RE_Invertedcross || script is RE_EnchantingTable || script is RE_TimeVault);
        }

        internal static string BlockedReason(RandomEventUI ui, Button button)
        {
            int nativeIndex = ui.ButtonList.IndexOf(button);
            var script = ui.MainScript;
            if (script is RE_BlackMarket) return WorldActionExecutor.BlackMarketBlockedReason(nativeIndex, PlayData.TSavedata != null ? PlayData.Soul : 0);
            var bloodKey = script as RE_BloodKey;
            var knowledge = script as RE_EatingKnowledge;
            if ((nativeIndex == 0 && bloodKey != null && !HasPartyTarget(member => member.Hp > bloodKey.eachHp)) ||
                (script is RE_Medicaltent && nativeIndex >= 0 && nativeIndex <= 1 &&
                    !HasPartyTarget(member => member.Incapacitated == (nativeIndex == 0))))
                return "EVENT_TARGET_UNAVAILABLE";
            if (nativeIndex >= 0 && nativeIndex <= 1 && knowledge != null && knowledge.SkillLists.Count == 0)
                return "EVENT_SKILLS_UNAVAILABLE";
            if (nativeIndex == 1 && script is RE_GoldenOven && !HasBackpackItem(GDEItemKeys.Item_Consume_Bread, 3))
                return "EVENT_BREAD_REQUIRED";
            var alchemist = script as RE_AlchemistHouse;
            var library = script as RE_Library;
            var warehouse = script as RE_abandonedwarehouse;
            bool needsKey = (nativeIndex == 1 && script is RE_ArtifactVendor) ||
                (nativeIndex == 0 && (script is RE_BloodFestival || (alchemist != null && alchemist.State) ||
                    (library != null && library.State) || (warehouse != null && warehouse.flag)));
            if (needsKey && !HasBackpackItem(GDEItemKeys.Item_Misc_Item_Key, 1)) return "EVENT_KEY_REQUIRED";
            if (!NeedsStagedItem(script, nativeIndex)) return null;
            InventoryManager slot = VisibleSlot(ui);
            List<ItemBase> contents = slot != null && ReferenceEquals(ui.MainScript.MyInven, slot)
                ? slot.InventoryItems : null;
            return InputBlockedReason(ui.MainScript, nativeIndex, contents);
        }

        internal static string InputBlockedReason(RandomEventBaseScript script, int nativeIndex, List<ItemBase> contents)
        {
            if (!NeedsStagedItem(script, nativeIndex)) return null;
            if (contents == null || contents.Count == 0) return "EVENT_ITEM_SLOT_UNAVAILABLE";
            ItemBase item = contents[0];
            if (item == null) return "EVENT_ITEM_REQUIRED";
            return Eligible(script, item) ? null : "EVENT_ITEM_INELIGIBLE";
        }

        internal static bool HasBackpackItem(string key, int count)
        {
            var bag = PartyInventory.InvenM;
            return bag != null && bag.FindItem(key) >= count;
        }

        private static InventoryManager Backpack()
        {
            InventoryManager bag = PartyInventory.InvenM;
            TempSaveData run = PlayData.TSavedata;
            return bag != null && run != null && ReferenceEquals(run.Inventory, bag.InventoryItems) ? bag : null;
        }

        private static InventoryManager EquippedSource(int charIndex)
        {
            TempSaveData run = PlayData.TSavedata;
            FieldSystem field = FieldSystem.instance;
            if (charIndex < 0 || run == null || run.Party == null || charIndex >= run.Party.Count ||
                field == null || field.PartyWindow == null || charIndex >= field.PartyWindow.Count) return null;
            Character character = run.Party[charIndex];
            AllyWindow window = field.PartyWindow[charIndex];
            var source = window == null || !window.isActiveAndEnabled ? null : window.MyInven;
            return source != null && source.isActiveAndEnabled && character != null &&
                ReferenceEquals(source.Info, character) && ReferenceEquals(source.InventoryItems, character.Equip)
                ? source : null;
        }

        internal static InventoryManager StageSource(CommandPayload payload, out int index)
        {
            index = -1;
            if (payload.itemIndex.HasValue && !payload.charIndex.HasValue && !payload.equipSlot.HasValue)
            {
                index = payload.itemIndex.Value;
                return Backpack();
            }
            if (!payload.itemIndex.HasValue && payload.charIndex.HasValue && payload.equipSlot.HasValue)
            {
                index = payload.equipSlot.Value;
                return EquippedSource(payload.charIndex.Value);
            }
            return null;
        }

        internal static bool CanStage(RandomEventUI ui, InventoryManager source, InventoryManager slot, int index)
        {
            bool hasApply = ui != null && ui.ButtonList != null && ui.ButtonList.FindIndex(button =>
                button != null && button.isActiveAndEnabled && button.IsInteractable() &&
                NeedsStagedItem(ui.MainScript, ui.ButtonList.IndexOf(button))) >= 0;
            List<ItemBase> contents = source == null ? null : source.InventoryItems;
            return hasApply && contents != null &&
                index >= 0 && index < contents.Count && slot != null &&
                !ReferenceEquals(contents, slot.InventoryItems) && slot.InventoryItems[0] == null &&
                contents[index] != null && CanStageItem(ui.MainScript, contents[index], contents[index].UnChangeable) &&
                !slot.OnDropSlot(contents[index]) &&
                ReferenceEquals(contents[index].MyManager, source) &&
                contents.FindAll(item => ReferenceEquals(item, contents[index])).Count == 1;
        }

        internal static bool CanStageItem(RandomEventBaseScript script, ItemBase item, bool locked)
        {
            return !locked && Eligible(script, item);
        }

        internal static ItemSlot EmptyDropTarget(InventoryManager slot)
        {
            if (slot == null || slot.InventoryItems[0] != null ||
                (ItemObject.itemBeingDragged != null && ItemObject.itemBeingDragged.DragItemData != null)) return null;
            ItemSlot target = slot.Align.transform.GetChild(0).GetComponent<ItemSlot>();
            return target != null && target.isActiveAndEnabled && ReferenceEquals(target.MyManager, slot) &&
                target.Number == 0 && target.Item == null ? target : null;
        }

        internal static void Publish(WorldSnapshotDto snapshot, RandomEventUI ui)
        {
            InventoryManager slot = VisibleSlot(ui);
            if (slot == null) return;
            snapshot.activeEvent.itemSlotCount = 1;
            if (EmptyDropTarget(slot) == null) return;
            InventoryManager bag = Backpack();
            foreach (WorldItemDto item in snapshot.inventory)
            {
                if (!CanStage(ui, bag, slot, item.index)) continue;
                snapshot.availableWorldActions.Add(WorldStateReader.MakeAction("event_stage_item",
                    "Place " + item.name + " in the event slot", "Move this backpack item into the event slot",
                    new Dictionary<string, object> { { "itemIndex", item.index } }));
            }
            foreach (PartyMemberDto member in snapshot.party)
            {
                InventoryManager source = EquippedSource(member.index);
                if (source == null) continue;
                foreach (WorldItemDto item in member.equips)
                {
                    if (!CanStage(ui, source, slot, item.index)) continue;
                    snapshot.availableWorldActions.Add(WorldStateReader.MakeAction("event_stage_item",
                        "Place " + item.name + " in the event slot", "Move this item from " + member.name + "'s equipment slot",
                        new Dictionary<string, object> { { "charIndex", member.index }, { "equipSlot", item.index } }));
                }
            }
        }

        internal static bool ConsumedOne(ItemBase original, int count, ItemBase remaining)
        {
            return count <= 1 ? remaining == null :
                ReferenceEquals(original, remaining) && remaining.StackCount == count - 1;
        }
    }

    internal sealed partial class WorldActionExecutor
    {
        private WorldTriggerResult ExecEquipmentEventOption(WorldSnapshotDto before, RandomEventUI ui, Button button, int optionIndex)
        {
            var script = ui.MainScript;
            var table = script as RE_EnchantingTable;
            var source = ui.MainEventObject;
            var slot = FieldItemEventActions.VisibleSlot(ui);
            var staged = slot == null ? null : slot.InventoryItems;
            var input = staged == null ? null : staged[0] as Item_Equip;
            var run = PlayData.TSavedata;
            if (source == null || source.BUseless || input == null || run == null ||
                (table != null && table.UseNum <= 0))
                return RejectEventOption(before, "EVENT_ITEM_SLOT_UNAVAILABLE");

            int priorUses = table == null ? 0 : table.UseNum;
            bool tradesForReward = table == null && button == ui.ButtonList[1];
            var priorEnchant = input.Enchant;
            var priorCurse = input.Curse;
            int priorCount = input.StackCount;
            bool priorIdentification = input._Isidentify;
            Func<bool> sameOwner = () => ReferenceEquals(PlayData.TSavedata, run) && source != null &&
                ReferenceEquals(ui.MainEventObject, source) && ReferenceEquals(ui.MainScript, script) &&
                ReferenceEquals(ui.MainInven, slot) && ReferenceEquals(slot.InventoryItems, staged) && staged.Count == 1;

            return TriggerEquipmentEventOption(before, optionIndex, () => button.onClick.Invoke(), latest =>
            {
                if (!sameOwner()) return false;
                if (tradesForReward)
                    return source.BUseless && staged[0] == null && latest.sceneMode == "reward" &&
                        latest.activeReward != null && latest.activeReward.Count > 0;
                if (latest.sceneMode != "event" || !ReferenceEquals(WorldStateReader.FindActive<RandomEventUI>(), ui) ||
                    ReferenceEquals(input.Enchant, priorEnchant)) return false;
                return table == null ? source.BUseless : table.UseNum == priorUses - 1;
            }, () =>
            {
                if (!sameOwner() || source.BUseless || !ReferenceEquals(WorldStateReader.FindActive<RandomEventUI>(), ui) ||
                    !ReferenceEquals(staged[0], input) || !ReferenceEquals(input.Enchant, priorEnchant) ||
                    !ReferenceEquals(input.Curse, priorCurse) || input.StackCount != priorCount ||
                    input._Isidentify != priorIdentification || (table != null && table.UseNum != priorUses) ||
                    FieldItemEventActions.NativeEquipmentRuleMatches(script, input)) return null;

                // Both callbacks branch synchronously. Grail shows PutConditionalItem; the table is silent.
                return table == null
                    ? "The Holy Grail did not accept the staged item. It remains in the event slot."
                    : "The enchanting table left the staged item unchanged and did not spend a use.";
            });
        }

        internal static WorldTriggerResult TriggerEquipmentEventOption(WorldSnapshotDto before, int optionIndex,
            Action click, Func<WorldSnapshotDto, bool> applied, Func<string> noEffect)
        {
            string detail = "event_btn=" + optionIndex;
            try { click(); }
            catch (Exception ex)
            {
                return WorldTriggerResult.OutcomeUnknown(500, "EVENT_CHOICE_UNVERIFIED",
                    "The native event option raised " + ex.GetType().Name + ".", before);
            }
            var clicked = new List<string> { "event_option_clicked:" + optionIndex };
            Func<WorldSnapshotDto, bool> fresh = latest => latest != null && latest.sessionId == before.sessionId &&
                latest.sequence > before.sequence;
            var result = VerifyTransition(before, detail, "EVENT_OPTION_APPLIED", "EVENT_CHOICE_UNVERIFIED",
                "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest => fresh(latest) && applied(latest),
                clicked, invokedFactsOnTimeout: clicked);
            var verify = result.customSettleEvaluator;
            result.customSettleEvaluator = (latest, timedOut) =>
            {
                string message = fresh(latest) && latest.sceneMode == "event" ? noEffect() : null;
                if (message == null) return verify(latest, timedOut);
                return new CustomSettleDecision
                {
                    done = true,
                    httpStatusCode = 409,
                    status = CommandStatus.Failed,
                    errorCode = "EVENT_ITEM_INELIGIBLE",
                    message = message,
                    detail = detail,
                    lifecyclePhase = "EVENT_OPTION_NO_EFFECT",
                    evidenceType = "EVENT_OPTION_NO_EFFECT",
                    provenFacts = new List<string>(clicked) { "staged_item_unchanged" },
                    retryPolicy = "REOBSERVE_AND_DECIDE"
                };
            };
            result.settleThroughRequestTimeout = true;
            return result;
        }

        private WorldTriggerResult ExecEventStageItem(WorldSnapshotDto before, CommandPayload payload, string expectedStateHash)
        {
            RandomEventUI ui = WorldStateReader.FindActive<RandomEventUI>();
            InventoryManager slot = FieldItemEventActions.VisibleSlot(ui);
            ItemSlot target = FieldItemEventActions.EmptyDropTarget(slot);
            int index;
            InventoryManager source = FieldItemEventActions.StageSource(payload, out index);
            if (before.sceneMode != "event" || !WorldStateReader.IsValidStateHash(expectedStateHash) ||
                target == null || !FieldItemEventActions.CanStage(ui, source, slot, index))
                return WorldTriggerResult.Reject(409, "EVENT_STAGE_UNAVAILABLE", "Refresh the event and select an offered item transfer.", before);

            List<ItemBase> contents = source.InventoryItems;
            ItemBase item = contents[index];
            int count = item.StackCount;
            try
            {
                // Reuse the empty mouse drop slot, without changing gamepad layout state.
                if (source is CharEquipInven)
                {
                    source.DelItem(index);
                    if (contents[index] == null) target.ItemInput(item);
                }
                else
                {
                    target.ItemInput(item);
                    if (ReferenceEquals(slot.InventoryItems[0], item)) source.DelItem(index);
                }
            }
            catch (Exception ex)
            {
                return WorldTriggerResult.OutcomeUnknown(500, "EVENT_STAGE_UNVERIFIED",
                    "The native event transfer raised " + ex.GetType().Name + ".", before);
            }
            return VerifyTransition(before, "ItemSlot.ItemInput", "EVENT_ITEM_STAGED", "EVENT_STAGE_UNVERIFIED",
                "REVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                    latest.sessionId == before.sessionId && latest.sceneMode == "event" &&
                    ReferenceEquals(WorldStateReader.FindActive<RandomEventUI>(), ui) &&
                    ReferenceEquals(FieldItemEventActions.VisibleSlot(ui), slot) &&
                    ReferenceEquals(source.InventoryItems, contents) && !contents.Exists(entry => ReferenceEquals(entry, item)) &&
                    ReferenceEquals(slot.InventoryItems[0], item) && item.StackCount == count);
        }

        private WorldTriggerResult ExecMidasConvert(WorldSnapshotDto before, RandomEventUI ui, Button button, string expectedStateHash)
        {
            if (before.sceneMode != "event" || !WorldStateReader.IsValidStateHash(expectedStateHash) ||
                WorldStateReader.FindActive<RewardInven>() != null)
                return WorldTriggerResult.Reject(409, "EVENT_CONVERSION_UNAVAILABLE", "Refresh the statue before converting the staged item.", before);

            var script = (RE_Midas)ui.MainScript;
            InventoryManager slot = FieldItemEventActions.VisibleSlot(ui);
            List<ItemBase> staged = slot.InventoryItems;
            ItemBase item = staged[0];
            int count = item.StackCount;
            int priorLimit = script.Money;
            int amount = Math.Min(priorLimit, item.Price());
            if (amount <= 0)
                return WorldTriggerResult.Reject(409, "EVENT_CONVERSION_UNAVAILABLE", "The statue has no conversion value remaining.", before);

            try { button.onClick.Invoke(); }
            catch (Exception ex)
            {
                return WorldTriggerResult.OutcomeUnknown(500, "EVENT_CONVERSION_UNVERIFIED",
                    "The native conversion raised " + ex.GetType().Name + ".", before);
            }
            return VerifyTransition(before, "RE_Midas.UseButton1", "EVENT_CONVERSION_REWARD_READY",
                "EVENT_CONVERSION_UNVERIFIED", "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                {
                    if (latest.sessionId != before.sessionId || latest.sceneMode != "reward" ||
                        script.Money != priorLimit - amount || !ReferenceEquals(slot.InventoryItems, staged) ||
                        !FieldItemEventActions.ConsumedOne(item, count, staged[0])) return false;
                    var reward = WorldStateReader.FindActive<RewardInven>();
                    List<ItemBase> contents = reward == null || reward.MyInven == null ? null : reward.MyInven.InventoryItems;
                    if (contents == null) return false;
                    List<ItemBase> actual = contents.FindAll(entry => entry != null);
                    return actual.Count == 1 && actual[0].itemkey == GDEItemKeys.Item_Misc_Gold && actual[0].StackCount == amount;
                }, new List<string> { "staged_item_consumed:1", "gold_reward:" + amount });
        }

        private WorldTriggerResult ExecBlackSmithRefine(WorldSnapshotDto before, RandomEventUI ui, Button button, string expectedStateHash)
        {
            EventObject source = ui.MainEventObject;
            if (before.sceneMode != "event" || !WorldStateReader.IsValidStateHash(expectedStateHash) ||
                source == null || source.BUseless || WorldStateReader.FindActive<SelectItemUI>() != null ||
                WorldStateReader.FindActive<RewardInven>() != null)
                return WorldTriggerResult.Reject(409, "EVENT_REFINEMENT_UNAVAILABLE", "Refresh the blacksmith's active event first.", before);

            InventoryManager slot = FieldItemEventActions.VisibleSlot(ui);
            List<ItemBase> staged = slot.InventoryItems;
            ItemBase input = staged[0];
            try { button.onClick.Invoke(); }
            catch (Exception ex)
            {
                return WorldTriggerResult.OutcomeUnknown(500, "EVENT_REFINEMENT_UNVERIFIED",
                    "The native refinement raised " + ex.GetType().Name + ".", before);
            }

            SelectItemUI opened = WorldStateReader.FindActive<SelectItemUI>();
            return VerifyTransition(before, "RE_BlackSmith.UseButton1", "EVENT_REFINEMENT_CHOICE_READY",
                "EVENT_REFINEMENT_UNVERIFIED", "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                {
                    if (latest.sessionId != before.sessionId || latest.sceneMode != "select_item" || !source.BUseless ||
                        !ReferenceEquals(slot.InventoryItems, staged) || staged[0] != null ||
                        opened == null || !ReferenceEquals(WorldStateReader.FindActive<SelectItemUI>(), opened)) return false;
                    List<ItemBase> results = CampAnvilActions.ReadOutcomeItems(latest);
                    return results != null && results.Count > 0 && results.TrueForAll(item =>
                        item != null && !ReferenceEquals(item, input) &&
                        (input is Item_Equip ? item is Item_Equip : item is Item_Passive));
                }, new List<string> { "staged_item_consumed", "native_event_used", "replacement_choices_visible" });
        }
    }
}
