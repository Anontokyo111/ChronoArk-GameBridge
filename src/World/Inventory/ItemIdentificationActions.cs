using System;
using System.Collections.Generic;
using GameDataEditor;
using UnityEngine;
using UnityEngine.UI;

namespace ChronoArkGameBridge
{
    internal static class ScrollItemSlots
    {
        internal sealed class Target
        {
            internal ItemObject control;
            internal List<ItemBase> items;
            internal int index;
            internal int? character;
            internal WorldItemDto publicItem;
        }

        internal static Item_Scroll Source(ItemBase candidate, string requiredKey, TempSaveData run, out int sourceIndex)
        {
            sourceIndex = -1;
            var scroll = candidate as Item_Scroll;
            if (scroll == null || scroll.itemkey != requiredKey ||
                scroll.StackCount <= 0 || run == null || run.Inventory == null)
                return null;
            sourceIndex = run.Inventory.FindIndex(item => ReferenceEquals(item, scroll));
            return sourceIndex >= 0 && run.Inventory.FindAll(item => ReferenceEquals(item, scroll)).Count == 1 ? scroll : null;
        }

        internal static IEnumerable<Target> Targets(UI ui, InventoryManager inventory,
            List<InventoryManager> equipment, TempSaveData run, ItemBase source)
        {
            foreach (var target in ReadSlots(ui, inventory, run.Inventory, run, source, null))
                yield return target;
            if (run.Party == null || equipment == null) yield break;
            for (int character = 0; character < run.Party.Count && character < equipment.Count; character++)
            {
                var member = run.Party[character];
                if (member == null) continue;
                foreach (var target in ReadSlots(ui, equipment[character], member.Equip, run, source, character))
                    yield return target;
            }
        }

        private static IEnumerable<Target> ReadSlots(UI ui, InventoryManager manager,
            List<ItemBase> items, TempSaveData run, ItemBase source, int? character)
        {
            if (manager == null || !manager.isActiveAndEnabled || !manager.ItemView || manager.Align == null ||
                !ReferenceEquals(manager.UseScript, ui) || manager.InventoryItems == null || items == null)
                yield break;
            for (int i = 0; i < items.Count && i < manager.InventoryItems.Count && i < manager.Align.transform.childCount; i++)
            {
                ItemBase item = items[i];
                if (item == null || ReferenceEquals(item, source) || !ReferenceEquals(manager.InventoryItems[i], item)) continue;
                var slot = manager.Align.transform.GetChild(i).GetComponent<ItemSlot>();
                var control = slot != null && slot.Number == i && ReferenceEquals(slot.MyManager, manager)
                    ? slot.GetItem() : null;
                if (control == null || !control.isActiveAndEnabled || !ReferenceEquals(control.Item, item)) continue;
                var publicItem = WorldStateReader.ReadItem(item, character.HasValue ? "equip" : "inventory", i, run);
                yield return new Target { index = i, character = character, items = items, control = control, publicItem = publicItem };
            }
        }
    }

    internal static class ItemIdentificationActions
    {
        internal const string Scene = "identify_item";
        internal const string Select = "identify_item_select";

        internal static Item_Scroll Source(UI_Identify ui, TempSaveData run, out int sourceIndex)
        {
            return ScrollItemSlots.Source(ui != null && !ui.Destoryed ? ui.UseItem : null,
                GDEItemKeys.Item_Scroll_Scroll_Identify, run, out sourceIndex);
        }

        internal static IEnumerable<ScrollItemSlots.Target> Targets(UI_Identify ui, TempSaveData run, ItemBase source)
        {
            foreach (var target in ScrollItemSlots.Targets(ui, ui.Inven, ui.Equip, run, source))
                if (target.publicItem.identificationStatus == "UNIDENTIFIED") yield return target;
        }

        internal static Button CancelButton(UI_Identify ui)
        {
            var button = ui != null && ui.CancelButton != null ? ui.CancelButton.GetComponent<Button>() : null;
            return button != null && button.isActiveAndEnabled && button.IsInteractable() ? button : null;
        }

        internal static void Publish(WorldSnapshotDto snapshot, UI_Identify ui)
        {
            snapshot.sceneMode = Scene;
            TempSaveData run = PlayData.TSavedata;
            int index;
            var source = Source(ui, run, out index);
            if (source == null) return;
            snapshot.itemIdentification = new ItemIdentificationDto
            {
                sourceItemIndex = index,
                prompt = ui.Text != null && ui.Text.isActiveAndEnabled ? WorldStateReader.Clean(ui.Text.text) : null
            };
            var artwork = new List<Sprite>();
            foreach (var target in Targets(ui, run, source))
            {
                var payload = new Dictionary<string, object>();
                if (target.character.HasValue)
                {
                    payload.Add("charIndex", target.character.Value);
                    payload.Add("equipSlot", target.index);
                }
                else
                {
                    payload.Add("itemIndex", target.index);
                }
                snapshot.itemIdentification.targets.Add(new ItemIdentificationTargetDto
                {
                    itemIndex = target.character.HasValue ? (int?)null : target.index,
                    charIndex = target.character,
                    equipSlot = target.character.HasValue ? (int?)target.index : null,
                    appearance = WorldStateReader.ReadVisibleArtwork(target.control.IconImage, artwork)
                });
                snapshot.availableWorldActions.Add(WorldStateReader.MakeAction(Select, target.publicItem.name,
                    "Identify the item in the indicated slot", payload));
            }
            if (CancelButton(ui) != null)
                snapshot.availableWorldActions.Add(WorldStateReader.MakeAction("world_cancel_ui", "Close", "Close the identification window"));
        }
    }

    internal sealed partial class WorldActionExecutor
    {
        private WorldTriggerResult ExecIdentifyItem(WorldSnapshotDto before, CommandPayload payload, string expectedHash)
        {
            if (before.sceneMode != ItemIdentificationActions.Scene || before.itemIdentification == null ||
                !WorldStateReader.IsValidStateHash(expectedHash))
                return WorldTriggerResult.Reject(409, "IDENTIFICATION_OBSERVATION_REQUIRED",
                    "Use the latest identification window observation.", before);
            var ui = WorldStateReader.FindActive<UI_Identify>();
            var run = PlayData.TSavedata;
            var field = FieldSystem.instance;
            int sourceIndex;
            var source = ItemIdentificationActions.Source(ui, run, out sourceIndex);
            if (source == null || sourceIndex != before.itemIdentification.sourceItemIndex || field == null ||
                field.BattleStartFlag || BattleSystem.instance != null)
                return WorldTriggerResult.Reject(409, "IDENTIFICATION_WINDOW_UNAVAILABLE", "The native scroll window is unavailable.", before);
            var inventoryManager = PartyInventory.InvenM;
            // The picker temporarily owns the displayed copies of the references. Its native
            // SelfDestroy refreshes the party inventory and restores the manager before DelItem.
            if (inventoryManager == null || inventoryManager.Nomanager || inventoryManager.Align == null ||
                inventoryManager.Align.transform.childCount <= sourceIndex || ui.DontDestroy ||
                !ReferenceEquals(inventoryManager.InventoryItems, run.Inventory) ||
                (!ReferenceEquals(source.MyManager, inventoryManager) && !ReferenceEquals(source.MyManager, ui.Inven)))
                return WorldTriggerResult.Reject(409, "IDENTIFICATION_SOURCE_UNAVAILABLE",
                    "The native scroll can no longer be consumed from the party inventory.", before);

            bool inventoryTarget = payload.itemIndex.HasValue && !payload.charIndex.HasValue && !payload.equipSlot.HasValue;
            bool equipTarget = !payload.itemIndex.HasValue && payload.charIndex.HasValue && payload.equipSlot.HasValue;
            if (!inventoryTarget && !equipTarget)
                return WorldTriggerResult.Reject(400, "IDENTIFICATION_TARGET_REQUIRED",
                    "Select a backpack item or a party member's equipment slot.", before);
            int index = inventoryTarget ? payload.itemIndex.Value : payload.equipSlot.Value;
            if (!before.itemIdentification.targets.Exists(target => target.itemIndex == payload.itemIndex &&
                target.charIndex == payload.charIndex && target.equipSlot == payload.equipSlot))
                return WorldTriggerResult.Reject(409, "IDENTIFICATION_TARGET_UNAVAILABLE", "The selected slot was not offered by the window.", before);
            ScrollItemSlots.Target chosen = null;
            foreach (var target in ItemIdentificationActions.Targets(ui, run, source))
            {
                if (target.character == payload.charIndex && target.index == index)
                {
                    chosen = target;
                    break;
                }
            }
            if (chosen == null)
                return WorldTriggerResult.Reject(409, "IDENTIFICATION_TARGET_UNAVAILABLE", "The selected visible item is unavailable.", before);

            var inventory = run.Inventory;
            var selected = chosen.control.Item;
            int stackBefore = source.StackCount;
            // This is the target handler installed on the native identification inventory.
            ui.ItemUse(chosen.control);
            return VerifyTransition(before, "UI_Identify.ItemUse", "ITEM_IDENTIFIED", "ITEM_IDENTIFICATION_UNVERIFIED",
                "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                    !WindowActive(ui) && latest.sessionId == before.sessionId &&
                    ReferenceEquals(FieldSystem.instance, field) && ReferenceEquals(PlayData.TSavedata, run) &&
                    ReferenceEquals(run.Inventory, inventory) && latest.sceneMode == "overworld" &&
                    ItemStillInIdentificationSlot(run, chosen, selected) &&
                    MapInventoryItemConsumed(inventory, sourceIndex, source, stackBefore) &&
                    WorldStateReader.ReadItem(selected, chosen.publicItem.itemType, index, run).identified,
                new List<string> { "identification_scroll_consumed", "selected_item_identified" });
        }

        private static bool ItemStillInIdentificationSlot(TempSaveData run, ScrollItemSlots.Target target, ItemBase item)
        {
            List<ItemBase> current = run.Inventory;
            if (target.character.HasValue)
            {
                int index = target.character.Value;
                if (run.Party == null || index >= run.Party.Count || run.Party[index] == null) return false;
                current = run.Party[index].Equip;
            }
            return ReferenceEquals(current, target.items) && target.index < current.Count &&
                ReferenceEquals(current[target.index], item);
        }

        private WorldTriggerResult ExecCancelIdentification(WorldSnapshotDto before)
        {
            var ui = WorldStateReader.FindActive<UI_Identify>();
            var button = ItemIdentificationActions.CancelButton(ui);
            var run = PlayData.TSavedata;
            int index;
            var source = ItemIdentificationActions.Source(ui, run, out index);
            if (button == null || source == null || before.itemIdentification == null ||
                index != before.itemIdentification.sourceItemIndex)
                return WorldTriggerResult.Reject(409, "IDENTIFICATION_WINDOW_UNAVAILABLE", "The identification window cannot be closed.", before);
            int stack = source.StackCount;
            var inventory = run.Inventory;
            button.onClick.Invoke();
            return VerifyTransition(before, "UI_Identify.CancelButton", "IDENTIFICATION_CANCELLED", "IDENTIFICATION_CANCEL_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest =>
                    !WindowActive(ui) && latest.sessionId == before.sessionId &&
                    ReferenceEquals(PlayData.TSavedata, run) && latest.sceneMode == "overworld" &&
                    ReferenceEquals(run.Inventory, inventory) && index < inventory.Count &&
                    ReferenceEquals(inventory[index], source) && source.StackCount == stack,
                new List<string> { "identification_window_closed", "scroll_retained" });
        }
    }
}
