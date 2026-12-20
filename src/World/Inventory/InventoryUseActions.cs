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
        // ==================== Inventory & Character Sheet ====================

        // ItemObject.PadUse2 IL_010c checks every layout, including stale entries.
        private static readonly Type[] ItemSelectionOwners = {
            typeof(RandomEventUI), typeof(RewardInven), typeof(UI_RedHammer), typeof(UI_Midas),
            typeof(UI_Enchant), typeof(UI_Identify), typeof(ArkPartsUI), typeof(UI_CreateItem),
            typeof(CampAnvilEvent), typeof(UseNecklaceUI), typeof(BuyWindow), typeof(StoreIdentifyUI)
        };

        internal static bool PadSelectsItem()
        {
            return GamepadManager.TypeExist(ItemSelectionOwners);
        }

        private static bool ActiveItemSelector()
        {
            return ItemSelectionOwners.Any(type => UnityEngine.Object.FindObjectsOfType(type)
                .OfType<Behaviour>().Any(owner => owner.isActiveAndEnabled &&
                    (!(owner is UI) || !((UI)owner).Destoryed)));
        }

        internal enum FieldInput { Inventory, StaleSelector, Blocked }
        internal enum FieldRoute { Blocked, Pad, Book, Recovery }

        internal static FieldInput ReadFieldInput()
        {
            if (!PadSelectsItem()) return FieldInput.Inventory;
            return ActiveItemSelector() ? FieldInput.Blocked : FieldInput.StaleSelector;
        }

        internal static FieldRoute FieldItemRoute(FieldInput input, bool book, bool recovery, bool bound)
        {
            if (input == FieldInput.Blocked) return FieldRoute.Blocked;
            if (book) return bound ? FieldRoute.Book : FieldRoute.Blocked;
            if (input == FieldInput.Inventory) return FieldRoute.Pad;
            return recovery && bound ? FieldRoute.Recovery : FieldRoute.Blocked;
        }

        internal static FieldRoute FieldItemRoute(FieldInput input, ItemObject control, ItemBase item,
            int index, bool requiresTarget)
        {
            if (control == null) return FieldRoute.Blocked;
            bool book = !requiresTarget && IsConsumableSkillBook(MapConsumeScript(item));
            bool recovery = requiresTarget && input == FieldInput.StaleSelector &&
                ((item is Item_Consume && item.Active && item.itemkey == GDEItemKeys.Item_Consume_Bread) ||
                 (item is Item_Potions && item.itemkey == GDEItemKeys.Item_Potions_Potion_heal));
            var ui = UIManager.NowActiveUI;
            bool bound = ReferenceEquals(control.MyManager, PartyInventory.InvenM) &&
                control.MySlot != null && control.MySlot.Number == index &&
                (ui == null || !ui.isActiveAndEnabled || ui.Destoryed);
            return FieldItemRoute(input, book, recovery, bound);
        }

        // PadUse2 IL_0394..03c4. A deferred use binds the item for native target selection.
        internal static void InvokeFieldRecovery(bool healPotion, Func<bool> use, Action settle, Action bind)
        {
            // Unlike bread, the field potion binds first and ignores the return value (IL_0498..04b3).
            if (healPotion)
            {
                bind();
                use();
                return;
            }
            if (use()) settle();
            else bind();
        }

        internal static void InvokeFieldBook(Func<bool> use, Action settle, ref string detail)
        {
            // Mouse IL_04ef..050d and pad IL_0394..03b2 share this exact branch.
            detail += "; ITEM_USE_ENTERED";
            if (!use())
            {
                detail += "; ITEM_USE_RETURNED_FALSE";
                return;
            }
            // The six consumable skill books queue their selector through DelayInput.
            detail += "; SKILL_SELECTION_QUEUED";
            settle();
            detail += "; INVENTORY_USE_RETURNED";
        }

        private WorldTriggerResult ExecUseInventoryItem(WorldSnapshotDto before, CommandPayload p)
        {
            if (!p.itemIndex.HasValue)
                return WorldTriggerResult.Reject(400, "MISSING_ITEM_INDEX", "payload.itemIndex is required.", before);

            FieldSystem field = FieldSystem.instance;
            if (before.sceneMode != "overworld" || !CanStartMapInventoryUse(field))
                return WorldTriggerResult.Reject(409, "INVENTORY_USE_UNAVAILABLE", "The field cannot start an inventory action.", before);

            TempSaveData save = PlayData.TSavedata;
            int itemIndex = p.itemIndex.Value;
            List<ItemBase> inventory = save != null ? save.Inventory : null;
            if (inventory == null || itemIndex < 0 || itemIndex >= inventory.Count)
                return WorldTriggerResult.Reject(400, "INVALID_ITEM_INDEX", "Inventory item index out of range.", before);

            ItemBase item = inventory[itemIndex];
            if (item == null)
                return WorldTriggerResult.Reject(409, "EMPTY_ITEM_SLOT", "Inventory slot is empty.", before);
            var visibleItem = before.inventory.Find(row => row.index == itemIndex);
            if ((visibleItem != null && visibleItem.identified && EndgameSanctuaryActions.IsScroll(visibleItem.key)) ||
                p.itemKey != null)
                return ExecEndgameScroll(before, p, visibleItem);

            bool requiresTarget;
            bool allowsIncapacitated;
            if (!CanUseMapInventoryItem(item, out requiresTarget, out allowsIncapacitated))
                return WorldTriggerResult.Reject(409, "ITEM_NOT_USABLE_ON_MAP", "The item has no supported field use.", before);

            Item_Skill skillBook = item as Item_Skill;
            var modal = MapInventoryModalFor(item);
            bool opensSkillChooser = modal == MapInventoryModal.Skill;
            bool spendsKey = MapConsumeScript(item) == "SmallChest";
            bool opensIdentification = item is Item_Scroll && item.itemkey == GameDataEditor.GDEItemKeys.Item_Scroll_Scroll_Identify;
            bool opensGiftWindow = modal == MapInventoryModal.Gift;
            SaveBinding giftSave = opensGiftWindow ? SaveBinding.Capture() : null;
            if (opensGiftWindow && (giftSave == null || WorldStateReader.FindActive<GiftItemWindow>() != null))
                return WorldTriggerResult.Reject(409, "GIFT_POUCH_UNAVAILABLE", "A fresh gift window cannot be bound to this save.", before);
            if (opensIdentification && WorldStateReader.FindActive<UI_Identify>() != null)
                return WorldTriggerResult.Reject(409, "IDENTIFICATION_WINDOW_ALREADY_OPEN", "Close the existing identification window first.", before);
            string bookSkillKey = skillBook != null && skillBook.SkillData != null ? skillBook.SkillData.Key : null;
            if (opensSkillChooser && ((skillBook != null && string.IsNullOrEmpty(bookSkillKey)) || before.selectSkill != null
                || WorldStateReader.FindActiveSelectSkillList() != null))
                return WorldTriggerResult.Reject(409, "SKILL_BOOK_UNAVAILABLE", "A fresh skill book chooser cannot be bound.", before);

            if (requiresTarget != p.charIndex.HasValue)
                return WorldTriggerResult.Reject(400, requiresTarget ? "MISSING_CHAR_INDEX" : "UNEXPECTED_CHAR_INDEX",
                    requiresTarget ? "Select a party member for this item." : "This item's field use does not accept a party member.", before);

            Character target = null;
            int charIndex = p.charIndex.GetValueOrDefault();
            if (requiresTarget)
            {
                if (save.Party == null || charIndex < 0 || charIndex >= save.Party.Count)
                    return WorldTriggerResult.Reject(400, "INVALID_CHAR_INDEX", "Party member index out of range.", before);
                target = save.Party[charIndex];
                if (!CanUseMapInventoryItemOn(item, target, allowsIncapacitated)
                    || FindMapItemTarget(field, target) == null)
                    return WorldTriggerResult.Reject(409, "ITEM_TARGET_UNAVAILABLE", "This party member is not a valid field target.", before);
            }

            InventoryManager manager = PartyInventory.InvenM;
            ItemObject itemControl = MapInventoryControl(inventory, itemIndex, item);
            if (itemControl == null)
                return WorldTriggerResult.Reject(409, "ITEM_CONTROL_UNAVAILABLE", "The visible inventory control is not bound to the requested item.", before);

            int keyCount = spendsKey ? manager.FindItem(GameDataEditor.GDEItemKeys.Item_Misc_Item_Key) : 0;
            UI previousModal = FindMapInventoryModal(modal);
            if (previousModal != null)
                return WorldTriggerResult.Reject(409, "INVENTORY_MODAL_ALREADY_OPEN", "A fresh inventory window cannot be bound.", before);

            int stackBefore = item.StackCount;
            Item_Active chargedItem = item as Item_Active;
            int chargeBefore = chargedItem == null ? 0 : chargedItem.ChargeNow;
            bool targetSubmitted = false;
            bool targetAccepted = false;
            int targetHpBefore = target != null ? target.Hp : 0;
            bool targetWasIncapacitated = target != null && target.Incapacitated;
            int usesBefore = target != null ? CountMapItemUses(save, item) : 0;
            string detail = "itemIndex=" + itemIndex + (requiresTarget ? "; charIndex=" + charIndex : "");

            FieldInput input = ReadFieldInput();
            FieldRoute route = FieldItemRoute(input, itemControl, item, itemIndex, requiresTarget);
            detail += "; ITEM_CONTROL_BOUND; PAD_INPUT_OWNER=" + (input == FieldInput.Inventory ? "inventory" : "selector")
                + "; FIELD_INPUT=" + input + "; FIELD_ROUTE=" + route;
            if (route == FieldRoute.Blocked)
            {
                if (input == FieldInput.Inventory)
                    return WorldTriggerResult.Reject(409, "ITEM_CONTROL_UNAVAILABLE", "Book input is not bound.", before);
                var blocked = WorldTriggerResult.Reject(409, "PAD_INPUT_OWNER", "An item selector owns input.", before);
                blocked.detail = detail;
                return blocked;
            }
            try
            {
                if (route == FieldRoute.Book)
                {
                    InvokeFieldBook(item.Use, () => manager.UseItem(manager, itemIndex), ref detail);
                }
                else if (route == FieldRoute.Recovery)
                {
                    // Preserve the potion discovery side effect at IL_0000..0055.
                    if (item is Item_Potions)
                    {
                        var found = SaveManager.NowData.unlockList.FoundConsumable;
                        if (!found.Contains(item.itemkey)) found.Add(item.itemkey);
                    }
                    InvokeFieldRecovery(item is Item_Potions && !item.Active, item.Use, () => manager.UseItem(manager, itemIndex),
                        () => field.UseingItemObject = item);
                }
                else
                {
                    detail += "; PAD_USE_ENTERED";
                    itemControl.PadUse2();
                    detail += "; PAD_USE_RETURNED";
                }
            }
            catch (Exception)
            {
                var unknown = WorldTriggerResult.OutcomeUnknown(504, "OUTCOME_UNKNOWN",
                    "Native inventory use interrupted.", before);
                unknown.detail = detail;
                return unknown;
            }
            // Item/reward pickers are instantiated in the native call. Skill pickers can
            // be queued and are bound by their exact source callback when they appear.
            UI openedModal = FindMapInventoryModal(modal);
            var pouchWindow = openedModal as GiftItemWindow;

            Func<bool> sameFieldBinding = () => ReferenceEquals(PlayData.TSavedata, save) &&
                ReferenceEquals(FieldSystem.instance, field) && field != null && !field.BattleStartFlag &&
                ReferenceEquals(save.Inventory, inventory);
            Func<bool> giftBound = () => opensGiftWindow && giftSave.Matches() && pouchWindow != null &&
                ReferenceEquals(pouchWindow, UIManager.NowActiveUI) && pouchWindow.isActiveAndEnabled &&
                !pouchWindow.Destoryed && GiftItemActions.Visible(pouchWindow.transform);
            var result = WorldTriggerResult.PendingEvaluation(before, detail, (after, isTimeout) =>
            {
                bool sameField = sameFieldBinding() && after != null && WorldStateReader.IsValidStateHash(after.stateHash)
                    && string.Equals(before.sessionId, after.sessionId, StringComparison.Ordinal)
                    && string.Equals(before.unitySceneName, after.unitySceneName, StringComparison.Ordinal)
                    && before.overworld != null && after.overworld != null
                    && string.Equals(before.overworld.stageKey, after.overworld.stageKey, StringComparison.Ordinal);
                bool itemConsumed = sameField && MapInventoryItemConsumed(inventory, itemIndex, item, stackBefore);
                if (opensGiftWindow)
                {
                    bool bound = sameField && giftBound() &&
                        after.activeUiType == "GiftItemWindow" && after.giftItemWindow != null &&
                        after.giftItemWindow.canConfirm && GiftItemActions.Owner(pouchWindow).token == after.giftItemWindow.modalSessionId;
                    return EvaluateMapInventoryModal(modal, false, false, itemConsumed, false, bound, isTimeout, detail);
                }
                if (opensIdentification && sameField && after.sceneMode == ItemIdentificationActions.Scene &&
                    after.itemIdentification != null && after.itemIdentification.sourceItemIndex == itemIndex &&
                    ReferenceEquals(inventory[itemIndex], item) && item.StackCount == stackBefore)
                {
                    int sourceIndex;
                    var ui = WorldStateReader.FindActive<UI_Identify>();
                    if (ReferenceEquals(ItemIdentificationActions.Source(ui, save, out sourceIndex), item))
                        return CustomSettleDecision.Succeeded(CommandStatus.SucceededAwaitingModalChoice,
                            "IDENTIFICATION_TARGET_PENDING", "Opened the identification window for this scroll.",
                            detail, "UI_Identify", "IDENTIFICATION_WINDOW_OPENED");
                }
                bool sameTarget = sameField && target != null && save.Party != null && charIndex < save.Party.Count
                    && ReferenceEquals(save.Party[charIndex], target);

                if (sameTarget && !targetSubmitted && after.sceneMode == "overworld" && !isTimeout
                    && itemIndex < inventory.Count && ReferenceEquals(inventory[itemIndex], item) && item.StackCount == stackBefore
                    && field.TargetSelecting && !field.FieldTarget
                    && ReferenceEquals(field.UseingItemObject, item)
                    && field.Usingitem != null && ReferenceEquals(field.Usingitem.MyItem, item))
                {
                    AllyWindow window = FindMapItemTarget(field, target);
                    if (window != null && CanUseMapInventoryItemOn(item, target, allowsIncapacitated)
                        && !field.Usingitem.CantTarget(target))
                    {
                        targetHpBefore = target.Hp;
                        targetWasIncapacitated = target.Incapacitated;
                        usesBefore = CountMapItemUses(save, item);
                        targetSubmitted = true;
                        // AllyWindow.Click has a second log write for incapacitated
                        // targets after Target has already nulled the item reference.
                        if (target.Incapacitated) field.Target(window);
                        else window.Click();
                        openedModal = FindMapInventoryModal(modal);
                        targetAccepted = !field.TargetSelecting && !field.FieldTarget &&
                            (chargedItem != null
                                ? MapInventoryChargeSpent(inventory, itemIndex, chargedItem, stackBefore, chargeBefore)
                                : MapInventoryItemConsumed(inventory, itemIndex, item, stackBefore) &&
                                    CountMapItemUses(save, item) == usesBefore + 1);
                        return CustomSettleDecision.Continue();
                    }
                }

                bool targetSelectionClosed = sameField && !field.TargetSelecting && !field.FieldTarget;
                if (modal != MapInventoryModal.None)
                {
                    bool boundTarget = !requiresTarget || (sameTarget && targetAccepted && targetSelectionClosed &&
                        CountMapItemUses(save, item) == usesBefore + 1);
                    bool boundKey = !spendsKey || manager.FindItem(GameDataEditor.GDEItemKeys.Item_Misc_Item_Key) == keyCount - 1;
                    UI live = opensSkillChooser ? FindMapInventoryModal(modal) : openedModal;
                    bool ready = sameField && boundTarget && boundKey && MapInventoryModalReady(live, previousModal, item, after);
                    bool retained = sameField && MapInventorySourceRetained(inventory, itemIndex, item, stackBefore);
                    return EvaluateMapInventoryModal(modal, live is RewardInven, modal == MapInventoryModal.EquipmentTarget,
                        itemConsumed, retained, ready, isTimeout, detail);
                }
                if (chargedItem != null)
                {
                    return EvaluateMapRevival(
                        sameTarget && targetAccepted && targetSelectionClosed && after.sceneMode == "overworld" &&
                            MapInventoryChargeSpent(inventory, itemIndex, chargedItem, stackBefore, chargeBefore),
                        sameTarget && targetWasIncapacitated && !target.Incapacitated && target.Hp > 0,
                        isTimeout, detail);
                }
                bool targetUseRecorded = sameTarget && targetAccepted && targetSelectionClosed
                    && CountMapItemUses(save, item) == usesBefore + 1;
                bool targetChanged = sameTarget && (target.Hp > targetHpBefore || (targetWasIncapacitated && !target.Incapacitated));
                return EvaluateMapInventoryUse(itemConsumed, false, false, requiresTarget,
                    targetUseRecorded, targetChanged, targetSelectionClosed && after.sceneMode == "overworld", isTimeout, detail);
            });
            result.frameSignal = () =>
            {
                if (!sameFieldBinding()) return null;
                bool consumed = MapInventoryItemConsumed(inventory, itemIndex, item, stackBefore);
                if (opensGiftWindow)
                    return consumed && giftBound() && GiftItemActions.Ready(pouchWindow) ? (object)pouchWindow.GetInstanceID() : null;
                if (requiresTarget && !targetSubmitted && field.TargetSelecting && !field.FieldTarget &&
                    ReferenceEquals(field.UseingItemObject, item) && field.Usingitem != null &&
                    ReferenceEquals(field.Usingitem.MyItem, item) && FindMapItemTarget(field, target) != null)
                    return "bound_item_target";
                if (modal != MapInventoryModal.None)
                {
                    UI live = opensSkillChooser ? FindMapInventoryModal(modal) : openedModal;
                    int count = MapInventoryModalOptionCount(live, previousModal, item);
                    return count > 0 ? WithForeground(Tuple.Create(live.GetInstanceID(), count, consumed)) : null;
                }
                if (opensIdentification)
                {
                    var identification = WorldStateReader.FindActive<UI_Identify>();
                    int sourceIndex;
                    return identification != null && ReferenceEquals(ItemIdentificationActions.Source(identification, save, out sourceIndex), item)
                        ? (object)identification.GetInstanceID() : null;
                }
                bool chargeSpent = chargedItem != null &&
                    MapInventoryChargeSpent(inventory, itemIndex, chargedItem, stackBefore, chargeBefore);
                if (!consumed && !chargeSpent) return null;
                return Tuple.Create(field.TargetSelecting, field.FieldTarget, targetAccepted,
                    target != null ? target.Hp : 0, target != null && target.Incapacitated);
            };
            return result;
        }

        internal enum MapInventoryModal
        {
            None, Item, ItemOrReward, Skill, Reward, Gift, Enforce, EquipmentTarget
        }

        private static MapInventoryModal MapInventoryModalFor(ItemBase item)
        {
            if (item is Item_Skill || IsConsumableSkillBook(MapConsumeScript(item))) return MapInventoryModal.Skill;
            return ClassifyMapInventoryModal(MapConsumeScript(item), item is Item_Scroll ? item.itemkey : null);
        }

        internal static MapInventoryModal ClassifyMapInventoryModal(string consumeScript, string scrollKey)
        {
            switch (consumeScript)
            {
                case "ArtifactPouch":
                case "EquipPouch":
                case "SmallChest":
                    return MapInventoryModal.Item;
                case "DLC_Ticket":
                case "DLC_Ticket_Casino":
                    return MapInventoryModal.ItemOrReward;
                case "SkillLock":
                    return MapInventoryModal.Skill;
                case "Specialpackage":
                    return MapInventoryModal.Reward;
                case "FriendShipPouch":
                    return MapInventoryModal.Gift;
                case "Celestial":
                case "Ilya_PassiveConsume":
                    return MapInventoryModal.Enforce;
                case "RedHammer":
                    return MapInventoryModal.EquipmentTarget;
            }
            switch (scrollKey)
            {
                case "Scroll_Item": return MapInventoryModal.Reward;
                case "Scroll_Enchant":
                case "Scroll_Midas": return MapInventoryModal.EquipmentTarget;
                default: return MapInventoryModal.None;
            }
        }

        private static UI FindMapInventoryModal(MapInventoryModal modal)
        {
            switch (modal)
            {
                case MapInventoryModal.Item:
                    return WorldStateReader.FindActive<SelectItemUI>();
                case MapInventoryModal.ItemOrReward:
                    return (UI)WorldStateReader.FindActive<SelectItemUI>() ?? SingleActiveReward();
                case MapInventoryModal.Skill:
                    return WorldStateReader.FindActiveSelectSkillList();
                case MapInventoryModal.Reward:
                    return SingleActiveReward();
                case MapInventoryModal.Gift:
                    return WorldStateReader.FindActive<GiftItemWindow>();
                case MapInventoryModal.Enforce:
                    return WorldStateReader.FindActive<UI_Enforce>();
                case MapInventoryModal.EquipmentTarget:
                    return (UI)WorldStateReader.FindActive<UI_RedHammer>() ??
                        (UI)WorldStateReader.FindActive<UI_Enchant>() ?? WorldStateReader.FindActive<UI_Midas>();
                default:
                    return null;
            }
        }

        private static bool ForegroundMapInventoryModal(UI ui, UI previous)
        {
            return ui != null && !ReferenceEquals(ui, previous) && ReferenceEquals(ui, UIManager.NowActiveUI) &&
                ui.isActiveAndEnabled && !ui.Destoryed;
        }

        private static ItemBase EquipmentTargetSource(UI window)
        {
            if (window is UI_RedHammer) return ((UI_RedHammer)window).UseItem;
            if (window is UI_Enchant) return ((UI_Enchant)window).UseItem;
            return window is UI_Midas ? ((UI_Midas)window).UseItem : null;
        }

        private static int MapInventoryModalOptionCount(UI window, UI previous, ItemBase source)
        {
            if (!ForegroundMapInventoryModal(window, previous)) return 0;
            var items = window as SelectItemUI;
            if (items != null)
            {
                var buttons = CampAnvilActions.ResultButtons(items);
                return buttons.All(button => MapInventoryItemOptionBound(items, button, source)) ? buttons.Count : 0;
            }
            var skills = window as SelectSkillList;
            if (skills != null)
            {
                int count;
                return NativeInventorySkillChoicesReady(skills, source, out count) ? count : 0;
            }
            var reward = window as RewardInven;
            if (reward != null)
                return reward.MyInven != null && reward.MyInven.InventoryItems != null
                    ? reward.MyInven.InventoryItems.Count(item => item != null) : 0;
            var enforce = window as UI_Enforce;
            if (enforce != null)
            {
                var options = CampEnforceActions.Read(enforce);
                return options == null ? 0 : options.options.Count;
            }
            return ReferenceEquals(EquipmentTargetSource(window), source) ? 1 : 0;
        }

        private static bool MapInventoryItemOptionBound(SelectItemUI selector, RandomItemBtn button, ItemBase source)
        {
            if (!button.isActiveAndEnabled || !GiftItemActions.Visible(button.transform) ||
                !ReferenceEquals(button.Main, selector) || button.Name == null ||
                string.IsNullOrWhiteSpace(button.Name.text) || CampAnvilActions.ResultItem(button) == null) return false;
            string script = MapConsumeScript(source);
            if (script != "DLC_Ticket" && script != "DLC_Ticket_Casino") return button.itemClickDel == null;
            if (button.itemClickDel == null) return false;
            var handlers = button.itemClickDel.GetInvocationList();
            return handlers.Length == 1 && handlers[0].Method.Name == "AddToSave" &&
                handlers[0].Method.DeclaringType.FullName == "UseItem." + script &&
                handlers[0].Target is UseitemBase && ReferenceEquals(((UseitemBase)handlers[0].Target).MyItem, source);
        }

        private static bool MapInventoryModalReady(UI window, UI previous, ItemBase source, WorldSnapshotDto after)
        {
            if (!ForegroundMapInventoryModal(window, previous)) return false;
            var items = window as SelectItemUI;
            if (items != null)
            {
                var modal = after.selectItem;
                if (after.sceneMode != "select_item" || modal == null || modal.items.Count == 0) return false;
                var buttons = CampAnvilActions.ResultButtons(items);
                if (buttons.Count != modal.items.Count) return false;
                for (int i = 0; i < buttons.Count; i++)
                {
                    int identity;
                    if (!MapInventoryItemOptionBound(items, buttons[i], source) || modal.items[i].index != i ||
                        string.IsNullOrEmpty(modal.items[i].name) || !modal.itemInstances.TryGetValue(i, out identity) ||
                        identity != CampAnvilActions.Identity(CampAnvilActions.ResultItem(buttons[i]))) return false;
                }
                return true;
            }
            var skills = window as SelectSkillList;
            if (skills != null) return HasBoundInventorySkillOptions(after, skills, source);
            if (window is RewardInven)
            {
                int count = MapInventoryModalOptionCount(window, previous, source);
                return after.sceneMode == "reward" && count > 0 && after.rewardDetail != null &&
                    after.rewardDetail.itemCount == count;
            }
            if (window is UI_Enforce)
                return after.sceneMode == "enforce" && after.enforce != null && after.enforce.options.Count > 0;
            return WorldStateReader.IsPopupSnapshot(after, window.GetType().Name) &&
                ReferenceEquals(EquipmentTargetSource(window), source);
        }

        internal static bool MapInventorySourceRetained(List<ItemBase> inventory, int index, ItemBase item, int stackBefore)
        {
            return inventory != null && index >= 0 && index < inventory.Count && item != null && stackBefore > 0 &&
                ReferenceEquals(inventory[index], item) && item.StackCount == stackBefore &&
                CampAnvilActions.Occurrences(inventory, item) == 1;
        }

        internal static CustomSettleDecision EvaluateMapInventoryModal(MapInventoryModal expected, bool reward,
            bool consumeOnChoice, bool consumed, bool retained, bool boundReadableWindow, bool timedOut, string detail)
        {
            if (expected == MapInventoryModal.Gift)
                return EvaluateGiftPouchOpen(consumed, boundReadableWindow, timedOut, detail);
            bool sourceVerified = consumeOnChoice ? retained && !consumed : consumed && !retained;
            if (boundReadableWindow && sourceVerified)
            {
                if (consumed && (expected == MapInventoryModal.Reward || expected == MapInventoryModal.ItemOrReward) && reward)
                    return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "INVENTORY_REWARD_OPENED",
                        "The item was consumed and opened its reward window.", detail, "RewardInven", "INVENTORY_REWARD_OPENED");

                if ((expected == MapInventoryModal.Item || expected == MapInventoryModal.ItemOrReward) && !reward)
                    return InventoryChoicePending("INVENTORY_ITEM_CHOICE_PENDING", "SelectItemUI", "INVENTORY_ITEM_CHOOSER_OPENED", detail);
                if (consumed && expected == MapInventoryModal.Skill)
                    return InventoryChoicePending("INVENTORY_SKILL_CHOICE_PENDING", "SelectSkillList", "INVENTORY_SKILL_CHOOSER_OPENED", detail);
                if (consumed && expected == MapInventoryModal.Enforce)
                    return InventoryChoicePending("INVENTORY_ENFORCEMENT_PENDING", "UI_Enforce", "INVENTORY_ENFORCEMENT_OPENED", detail);
                if (retained && expected == MapInventoryModal.EquipmentTarget)
                    return InventoryChoicePending("INVENTORY_EQUIPMENT_TARGET_PENDING", null, "INVENTORY_EQUIPMENT_TARGET_OPENED", detail);
            }
            return timedOut
                ? CustomSettleDecision.Unknown(500, "INVENTORY_USE_UNVERIFIED",
                    "The item did not produce its expected window and inventory evidence.", "INVENTORY_USE_UNVERIFIED", detail)
                : CustomSettleDecision.Continue();
        }

        private static CustomSettleDecision InventoryChoicePending(string status, string modal, string evidence, string detail)
        {
            return CustomSettleDecision.Succeeded(CommandStatus.SucceededAwaitingModalChoice, status,
                "Opened the bound inventory choice window.", detail, modal, evidence);
        }

        internal static bool IsConsumableSkillBook(string script)
        {
            switch (script)
            {
                case "SkillBookCharacter":
                case "SkillBookCharacter_Rare":
                case "SkillBookLucy":
                case "SkillBookSuport":
                case "SkillBookInfinity":
                case "SkillBookLucy_Rare":
                    return true;
                default:
                    return false;
            }
        }

        internal static bool CanStartMapInventoryUse(FieldSystem field)
        {
            return field != null && !field.BattleStartFlag && !field.DelayWait && BattleSystem.instance == null &&
                UIManager.inst != null && UIManager.inst.TextDialogue != null && !UIManager.inst.TextDialogue.IsUseing &&
                UIManager.WaitUi != null && UIManager.WaitUi.Count == 0 &&
                !field.TargetSelecting && !field.FieldTarget && field.ClickDelegate == null;
        }

        internal static ItemObject MapInventoryControl(List<ItemBase> inventory, int index, ItemBase item)
        {
            var manager = PartyInventory.InvenM;
            if (item == null || inventory == null || index < 0 || index >= inventory.Count ||
                !ReferenceEquals(inventory[index], item) || manager == null || manager is ActiveInventory ||
                manager.ItemView || manager.Align == null || !ReferenceEquals(inventory, manager.InventoryItems) ||
                index >= manager.Align.transform.childCount || CampAnvilActions.Occurrences(inventory, item) != 1)
                return null;
            var slot = manager.Align.transform.GetChild(index).GetComponent<ItemSlot>();
            var control = slot != null && slot.Number == index && slot.MyManager == manager ? slot.GetItem() : null;
            return control != null && control.gameObject.activeInHierarchy && ReferenceEquals(control.Item, item) &&
                ReferenceEquals(item.MyManager, manager) ? control : null;
        }

        private static string MapConsumeScript(ItemBase item)
        {
            var consume = item as Item_Consume;
            return consume != null && consume.Data != null ? consume.Data.FieldUse : null;
        }

        internal static bool CanUseMapInventoryItem(ItemBase item, out bool requiresTarget, out bool allowsIncapacitated)
        {
            requiresTarget = false;
            allowsIncapacitated = false;
            if (item == null || item.StackCount <= 0) return false;

            Item_Active active = item as Item_Active;
            if (active != null)
            {
                bool canRevive = active.Data != null && active.Data.Special && active.Data.active_field &&
                    active.Active && active.ChargeNow > 0 && !active.Consume &&
                    active.Data.Target != null && active.Data.Target.Key == GameDataEditor.GDEItemKeys.s_targettype_deathally &&
                    active.UseClass != null && ReferenceEquals(active.UseClass.MyItem, active);
                requiresTarget = allowsIncapacitated = canRevive;
                return canRevive;
            }
            if (item is Item_Potions)
            {
                requiresTarget = true;
                return string.Equals(item.itemkey, GameDataEditor.GDEItemKeys.Item_Potions_Potion_heal, StringComparison.Ordinal);
            }
            Item_Consume consume = item as Item_Consume;
            if (consume == null)
            {
                var book = item as Item_Skill;
                return item.Active && (item is Item_Scroll || book != null && book.SkillData != null &&
                    !string.IsNullOrEmpty(book.SkillData.Key));
            }
            if (consume.Data == null || string.IsNullOrEmpty(consume.Data.FieldUse) || consume.Data.Target == null) return false;
            if (!item.Active || item.FieldNonLight) return false;
            var run = PlayData.TSavedata;
            switch (consume.Data.FieldUse)
            {
                case "SmallChest":
                    if (PartyInventory.InvenM == null || PartyInventory.InvenM.FindItem(GameDataEditor.GDEItemKeys.Item_Misc_Item_Key) < 1)
                        return false;
                    break;
                case "FriendShipPouch":
                    if (SaveBinding.Capture() == null || WorldStateReader.FindActive<GiftItemWindow>() != null) return false;
                    break;
                case "SkillLock":
                    if (run == null || !LockRuleReady(run.SpRule as SR_AllRandom)) return false;
                    break;
                case "Celestial":
                    if (run == null || run.Party == null || run.Party.Count < 2 ||
                        !run.Party.All(MapSkillsReady) || !run.Party.Any(HasNonDefaultMapSkill)) return false;
                    break;
                case "SkillBookCharacter_Rare":
                    if (run == null || run.Party == null || !run.Party.All(MapSkillsReady) ||
                        (run.SpRule != null && run.SpRule.RuleChange == null)) return false;
                    bool unlimited = run.SpRule != null && run.SpRule.RuleChange.CharacterRareSkillInfinityGet;
                    if (!run.Party.Any(character =>
                        (unlimited || (!character.SkillDatas.Any(skill => skill.SkillInfo.Rare) &&
                            !character.BasicSkill.SkillInfo.Rare)) &&
                        HasRareBookChoice(character))) return false;
                    break;
            }

            string target = consume.Data.Target.Key;
            allowsIncapacitated = target == GameDataEditor.GDEItemKeys.s_targettype_deathally;
            requiresTarget = target == GameDataEditor.GDEItemKeys.s_targettype_ally || allowsIncapacitated;
            return target == "null" || requiresTarget;
        }

        internal static bool CanUseMapInventoryItemOn(ItemBase item, Character target, bool allowsIncapacitated)
        {
            if (target == null || (target.Incapacitated && !allowsIncapacitated)) return false;
            if (item is Item_Active) return allowsIncapacitated && target.Incapacitated;
            Item_Consume consume = item as Item_Consume;
            switch (MapConsumeScript(consume))
            {
                case "SkillBookSuport":
                    if (!MapSkillsReady(target)) return false;
                    var data = target.GetData;
                    if (data == null || data.Role == null || data.Role.Key != GDEItemKeys.CharRole_Role_Support) return false;
                    var choices = PlayData.GetCharacterSkillNoOverLap(target, Rare: false);
                    return choices != null && choices.Count > 0;
                case "SkillLock":
                    var run = PlayData.TSavedata;
                    var rule = run == null ? null : run.SpRule as SR_AllRandom;
                    return LockRuleReady(rule) && MapSkillsReady(target) &&
                        target.SkillDatas.Any(skill => !ReferenceEquals(skill, target.BasicSkill) &&
                            skill.SkillInfo.Category.Key != GameDataEditor.GDEItemKeys.SkillCategory_DefultSkill && !rule.IsExistSkill(skill));
                case "Ilya_PassiveConsume":
                    var save = PlayData.TSavedata;
                    return save != null && save.IlyaPassive != null && target.KeyData != GDEItemKeys.Character_Ilya &&
                        !save.IlyaPassive.Contains(target.KeyData) && HasNonDefaultMapSkill(target);
                default:
                    return true;
            }
        }

        private static bool HasRareBookChoice(Character character)
        {
            var choices = PlayData.GetMySkills(character.KeyData, Rare: true);
            return choices != null && choices.Count > 0;
        }

        private static bool MapSkillReady(CharInfoSkillData skill)
        {
            var data = skill == null ? null : skill.SkillInfo;
            return data != null && data.Category != null && !string.IsNullOrEmpty(data.Category.Key) &&
                !string.IsNullOrEmpty(data.KeyID);
        }

        internal static bool LockRuleReady(SR_AllRandom rule)
        {
            return rule != null && rule.SaveSkill != null && rule.SaveSkill.All(MapSkillReady);
        }

        internal static bool MapSkillsReady(Character target)
        {
            return target != null && !string.IsNullOrEmpty(target.KeyData) && MapSkillReady(target.BasicSkill) &&
                target.SkillDatas != null && target.SkillDatas.All(MapSkillReady);
        }

        internal static bool HasNonDefaultMapSkill(Character target)
        {
            return MapSkillsReady(target) && target.SkillDatas.Any(skill =>
                !ReferenceEquals(skill, target.BasicSkill) &&
                skill.SkillInfo.Category.Key != GameDataEditor.GDEItemKeys.SkillCategory_DefultSkill &&
                skill.SkillInfo.KeyID != GameDataEditor.GDEItemKeys.Skill_S_SacrificeSkill);
        }

        internal static AllyWindow FindMapItemTarget(FieldSystem field, Character target)
        {
            if (field == null || target == null || field.FieldAllyAlign == null) return null;
            var windows = field.PartyWindow;
            return windows != null
                ? windows.Find(window => window != null && window.gameObject.activeInHierarchy && ReferenceEquals(window.Info, target))
                : null;
        }

        private static int CountMapItemUses(TempSaveData save, ItemBase item)
        {
            return save.UseItemKeys != null ? save.UseItemKeys.FindAll(key => string.Equals(key, item.itemkey, StringComparison.Ordinal)).Count : 0;
        }

        internal static bool MapInventoryItemConsumed(List<ItemBase> inventory, int index, ItemBase item, int stackBefore)
        {
            if (inventory == null || index < 0 || index >= inventory.Count || item == null || stackBefore <= 0) return false;
            ItemBase current = inventory[index];
            if (stackBefore > 1) return ReferenceEquals(current, item) && item.StackCount == stackBefore - 1;
            return current == null && !inventory.Exists(i => ReferenceEquals(i, item));
        }

        internal static bool MapInventoryChargeSpent(List<ItemBase> inventory, int index, Item_Active item, int stackBefore, int chargeBefore)
        {
            return inventory != null && index >= 0 && index < inventory.Count && item != null && chargeBefore > 0 &&
                ReferenceEquals(inventory[index], item) && item.StackCount == stackBefore && item.ChargeNow == chargeBefore - 1;
        }

        internal static CustomSettleDecision EvaluateMapRevival(bool chargeSpent, bool revived, bool timedOut, string detail)
        {
            if (chargeSpent && revived)
                return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "INVENTORY_ITEM_USE_COMPLETED",
                    "The field item spent one charge and revived the selected party member.",
                    detail, evidenceType: "INVENTORY_TARGETED_REVIVAL_APPLIED");
            return timedOut
                ? CustomSettleDecision.Unknown(500, "INVENTORY_USE_UNVERIFIED",
                    "Could not verify both the field charge and revival.", "INVENTORY_USE_UNVERIFIED", detail)
                : CustomSettleDecision.Continue();
        }

        private static bool NativeInventorySkillChoicesReady(SelectSkillList selector, ItemBase item, out int count)
        {
            var choices = WorldStateReader.ReadWorldSkillOptions(selector);
            count = choices != null ? choices.Count : 0;
            if (choices == null || choices.Count == 0) return false;
            bool interactable = false;
            foreach (var skill in choices)
            {
                var button = skill != null ? skill.MyButton : null;
                if (skill == null || skill.MySkill == null || button == null || button.ClickDelegate == null ||
                    !Array.Exists(button.ClickDelegate.GetInvocationList(), handler => IsMapInventorySkillHandler(handler, item)))
                    return false;
                interactable |= ActionEnumerator.IsLiveModalSkillOptionSelectable(skill, selector);
            }
            return interactable;
        }

        private static bool HasBoundInventorySkillOptions(WorldSnapshotDto after, SelectSkillList selector, ItemBase source)
        {
            ModalSelectionDto modal = after.selectSkill;
            List<Skill> options = WorldStateReader.ReadWorldSkillOptions(selector);
            if (after.sceneMode != "select_skill" || modal == null || string.IsNullOrEmpty(modal.modalSessionId)
                || !modal.optionsComplete || modal.options == null || options == null || modal.rawOptionCount != options.Count
                || modal.options.Count == 0 || modal.options.Count != options.Count
                || !modal.options.Exists(option => option != null && option.interactable))
                return false;
            foreach (ModalOptionDto option in modal.options)
            {
                if (option == null || string.IsNullOrEmpty(option.key) || option.optionIndex < 0 || option.optionIndex >= options.Count)
                    return false;
                Skill skill = options[option.optionIndex];
                SkillButton button = skill != null ? skill.MyButton : null;
                if (skill == null || !ReferenceEquals(option.worldSkill, skill) || skill.MySkill == null ||
                    !string.Equals(skill.MySkill.Key, option.key, StringComparison.Ordinal) || button == null || button.ClickDelegate == null
                    || !Array.Exists(button.ClickDelegate.GetInvocationList(), handler => IsMapInventorySkillHandler(handler, source)))
                    return false;
            }
            return true;
        }

        internal static bool IsMapInventorySkillHandler(Delegate handler, ItemBase source)
        {
            if (IsMapSkillBookHandler(handler, source)) return true;
            var script = handler != null ? handler.Target as UseItem.SkillLock : null;
            return script != null && ReferenceEquals(script.MyItem, source) && handler.Method.Name == "LockSkill";
        }

        internal static bool IsMapSkillBookHandler(Delegate handler, ItemBase skillBook)
        {
            if (handler == null || skillBook == null) return false;
            if (handler.Method.Name != "SkillAdd" && handler.Method.Name != "LucySkillAdd") return false;
            UseitemBase script = handler.Target as UseitemBase;
            return ReferenceEquals(handler.Target, skillBook) || (script != null && ReferenceEquals(script.MyItem, skillBook));
        }

        internal static CustomSettleDecision EvaluateMapInventoryUse(bool itemConsumed, bool skillBook, bool skillChooser,
            bool requiresTarget, bool targetUseRecorded, bool targetChanged, bool targetSelectionClosed, bool isTimeout, string detail)
        {
            if (itemConsumed && skillBook && skillChooser && (!requiresTarget || targetUseRecorded))
                return EvaluateMapInventoryModal(MapInventoryModal.Skill, false, false, itemConsumed, false, skillChooser, isTimeout, detail);

            if (itemConsumed && !skillBook && targetSelectionClosed
                && (!requiresTarget || targetUseRecorded))
                return CustomSettleDecision.Succeeded(CommandStatus.Succeeded, "INVENTORY_ITEM_USE_COMPLETED",
                    targetChanged ? "The item was consumed and the selected party member recovered."
                        : requiresTarget ? "The native item application consumed the item on the selected party member."
                        : "The item was consumed.",
                    detail, evidenceType: requiresTarget ? "INVENTORY_TARGETED_ITEM_APPLIED" : "INVENTORY_ITEM_CONSUMED");

            return isTimeout
                ? CustomSettleDecision.Unknown(500, "INVENTORY_USE_UNVERIFIED",
                    "The field inventory action did not produce verifiable item and target evidence.", "INVENTORY_USE_UNVERIFIED", detail)
                : CustomSettleDecision.Continue();
        }

        // ShiftClick checks the active definition, the four necklace keys and the
        // instance lock. InputInfo already bound Data, so do not construct a fresh
        // item (GetItem also runs initialization and icon loading) while observing.
        internal static bool CanDiscardInventoryItem(ItemBase item)
        {
            if (item == null || string.IsNullOrEmpty(item.itemkey) || item.StackCount <= 0 ||
                item.itemkey == GDEItemKeys.Item_Active_LucysNecklace ||
                item.itemkey == GDEItemKeys.Item_Active_LucysNecklace2 ||
                item.itemkey == GDEItemKeys.Item_Active_LucysNecklace3 ||
                item.itemkey == GDEItemKeys.Item_Active_LucysNecklace4) return false;
            try
            {
                var active = item as Item_Active;
                if (active != null || item.ItemTypeKey == GDESchemaKeys.Item_Active)
                {
                    if (active == null || active.Data == null || active.Data.Special || active.Data.Key != item.itemkey)
                        return false;
                }
                return !item.UnChangeable;
            }
            catch (Exception) { return false; } // An unreadable lock cannot authorize permanent deletion.
        }

        private WorldTriggerResult ExecDiscardInventoryItem(WorldSnapshotDto before, CommandPayload p)
        {
            if (!p.itemIndex.HasValue) return WorldTriggerResult.Reject(400, "MISSING_ITEM_INDEX", "payload.itemIndex is required.", before);
            var bag = PartyInventory.InvenM;
            var run = PlayData.TSavedata;
            var slots = bag != null ? bag.InventoryItems : null;
            int index = p.itemIndex.Value;
            if (slots == null || index < 0 || index >= slots.Count)
                return WorldTriggerResult.Reject(400, "INVALID_ITEM_INDEX", "Inventory item index out of range.", before);
            var item = slots[index];
            if (item == null || string.IsNullOrEmpty(item.itemkey) || item.StackCount <= 0)
                return WorldTriggerResult.Reject(409, "EMPTY_INVENTORY_SLOT", "No readable item at the requested inventory slot.", before);
            if (!CanDiscardInventoryItem(item) || slots.Count(slot => ReferenceEquals(slot, item)) != 1)
                return WorldTriggerResult.Reject(409, "INVENTORY_ITEM_PROTECTED", "This item cannot be discarded.", before);
            string key = item.itemkey;
            int initialStack = item.StackCount;
            int total = BagQuantity(key, bag);
            string label = PublicItemLabel(before.inventory, index, key);
            bag.DelItem(item, 1);
            return VerifyTransition(before, "Discard one " + label + " from slot " + index, "INVENTORY_ITEM_DISCARDED",
                "INVENTORY_DISCARD_UNVERIFIED", "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                    latest.sessionId == before.sessionId && ReferenceEquals(PlayData.TSavedata, run) &&
                    bag != null && ReferenceEquals(PartyInventory.InvenM, bag) &&
                    ReferenceEquals(slots, bag.InventoryItems) && index < slots.Count &&
                    (initialStack == 1
                        ? DiscardObserved(slots[index] == null, slots.Exists(slot => ReferenceEquals(slot, item)), total, BagQuantity(key, bag), 1)
                        : ReferenceEquals(slots[index], item) && item.itemkey == key &&
                            item.StackCount == initialStack - 1 && BagQuantity(key, bag) == total - 1),
                new List<string> { "INVENTORY_ITEM_DISCARDED", "discarded:" + label + "x1",
                    (initialStack == 1 ? "inventory_slot_emptied:" : "inventory_stack_decremented:") + index });
        }

        internal static bool DiscardObserved(bool emptySlot, bool itemStillPresent, int initial, int current, int quantity)
        {
            return emptySlot && !itemStillPresent && ItemTransferObserved(true, current, initial, quantity);
        }
    }
}
