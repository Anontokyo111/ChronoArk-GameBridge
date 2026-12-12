using System;
using System.Collections.Generic;

namespace ChronoArkGameBridge
{
    internal static class RelicActions
    {
        internal static bool IsReady(ArkPartsUI display, TempSaveData run, InventoryManager bag)
        {
            return display != null && display.isActiveAndEnabled && !display.Destoryed &&
                display.Inven != null && display.Inven.isActiveAndEnabled &&
                UIManager.inst != null && UIManager.inst.ArkPartsOn && BattleSystem.instance == null &&
                run != null && bag != null && bag.InventoryItems != null && run.Passive_Itembase != null &&
                ReferenceEquals(display.Inven.InventoryItems, run.Passive_Itembase) &&
                ReferenceEquals(bag.InventoryItems, run.Inventory);
        }

        // Native Item_Passive.RightClick uses the first empty slot; on a full display it
        // replaces the first relic the game permits moving.
        internal static int InstallSlot(List<ItemBase> slots)
        {
            int empty = slots.FindIndex(item => item == null);
            if (empty >= 0) return empty;
            return slots.FindIndex(item => item is Item_Passive && !item.UnChangeable);
        }

        internal static bool CanMove(Item_Passive item, InventoryManager from)
        {
            return item != null && !item.UnChangeable &&
                ReferenceEquals(item.MyManager, from) &&
                from.InventoryItems.FindAll(candidate => ReferenceEquals(candidate, item)).Count == 1;
        }

        internal static void Publish(WorldSnapshotDto snapshot, ArkPartsUI display)
        {
            snapshot.sceneMode = "relic_display";
            snapshot.availableWorldActions.Add(WorldStateReader.MakeAction("relic_display_close",
                "Close Relic Display", "Close the native relic display"));
            TempSaveData run = PlayData.TSavedata;
            InventoryManager bag = PartyInventory.InvenM;
            if (!IsReady(display, run, bag)) return;

            List<ItemBase> equipped = run.Passive_Itembase;
            snapshot.relicDisplay = new RelicDisplayDto
            {
                slotCount = equipped.Count,
                emptySlots = equipped.FindAll(item => item == null).Count
            };
            int slot = InstallSlot(equipped);
            if (slot >= 0)
            {
                ItemBase displaced = equipped[slot];
                for (int i = 0; i < run.Inventory.Count; i++)
                {
                    var item = run.Inventory[i] as Item_Passive;
                    if (!CanMove(item, bag)) continue;
                    string detail = displaced == null ? "Install in an empty relic slot"
                        : "Replace " + WorldStateReader.Clean(displaced.GetName);
                    if (item.Unchangeable) detail += ". This relic cannot be removed after installation";
                    snapshot.availableWorldActions.Add(WorldStateReader.MakeAction("relic_install",
                        "Install " + WorldStateReader.Clean(item.GetName), detail,
                        new Dictionary<string, object> { { "itemIndex", i }, { "slotIndex", slot } }));
                }
            }
            if (!run.Inventory.Exists(item => item == null)) return;
            for (int i = 0; i < equipped.Count; i++)
            {
                var item = equipped[i] as Item_Passive;
                if (!CanMove(item, display.Inven)) continue;
                snapshot.availableWorldActions.Add(WorldStateReader.MakeAction("relic_remove",
                    "Remove " + WorldStateReader.Clean(item.GetName), "Return this relic to the backpack",
                    new Dictionary<string, object> { { "slotIndex", i } }));
            }
        }
    }

    internal sealed partial class WorldActionExecutor
    {
        private WorldTriggerResult ExecRelicDisplayOpen(WorldSnapshotDto before)
        {
            EventObject stand = CampActions.ReadRelicDisplayStand(before);
            if (stand == null)
                return WorldTriggerResult.Reject(409, "RELIC_STAND_UNAVAILABLE", "Walk into the relic display's native interaction range.", before);
            TempSaveData run = PlayData.TSavedata;
            try { stand.EventTrigger(); }
            catch (Exception ex)
            {
                return WorldTriggerResult.OutcomeUnknown(500, "RELIC_DISPLAY_OPEN_UNVERIFIED",
                    "Native relic display interaction raised " + ex.GetType().Name + ".", before);
            }

            var result = VerifyTransition(before, "EventObject.EventTrigger", "RELIC_DISPLAY_OPENED", "RELIC_DISPLAY_OPEN_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest => latest.sceneMode == "relic_display" &&
                    ReferenceEquals(PlayData.TSavedata, run) && RelicActions.IsReady(
                        WorldStateReader.ResolveActivePopupRoot() as ArkPartsUI, run, PartyInventory.InvenM));
            result.settleThroughRequestTimeout = true;
            return result;
        }

        private WorldTriggerResult ExecRelicTransfer(CommandRequest request, WorldSnapshotDto before, CommandPayload payload, bool install)
        {
            if (!WorldStateReader.IsValidStateHash(request.expectedStateHash))
                return WorldTriggerResult.Reject(409, "RELIC_SNAPSHOT_REQUIRED", "Bind the transfer to the visible relic display.", before);

            ArkPartsUI display = WorldStateReader.ResolveActivePopupRoot() as ArkPartsUI;
            TempSaveData run = PlayData.TSavedata;
            InventoryManager bag = PartyInventory.InvenM;
            if (before.sceneMode != "relic_display" || !RelicActions.IsReady(display, run, bag))
                return WorldTriggerResult.Reject(409, "RELIC_DISPLAY_UNAVAILABLE", "The native relic display is unavailable.", before);

            List<ItemBase> equipped = run.Passive_Itembase;
            List<ItemBase> inventory = run.Inventory;
            int slot = payload.slotIndex.GetValueOrDefault(-1);
            int itemIndex = payload.itemIndex.GetValueOrDefault(-1);
            if (slot < 0 || slot >= equipped.Count ||
                (install && (itemIndex < 0 || itemIndex >= inventory.Count || RelicActions.InstallSlot(equipped) != slot)))
                return WorldTriggerResult.Reject(409, "RELIC_SLOT_CHANGED", "Refresh the relic display and its transfer actions.", before);

            var item = (install ? inventory[itemIndex] : equipped[slot]) as Item_Passive;
            InventoryManager source = install ? bag : display.Inven;
            if (!RelicActions.CanMove(item, source) || (!install && !inventory.Exists(entry => entry == null)))
                return WorldTriggerResult.Reject(409, "RELIC_TRANSFER_UNAVAILABLE", "The relic cannot be moved to the requested container.", before);
            ItemBase replaced = install ? equipped[slot] : null;
            try { item.RightClick(); }
            catch (Exception ex)
            {
                return WorldTriggerResult.OutcomeUnknown(500, "RELIC_TRANSFER_UNVERIFIED",
                    "Native relic transfer raised " + ex.GetType().Name + ".", before);
            }

            return VerifyTransition(before, "Item_Passive.RightClick", install ? "RELIC_INSTALLED" : "RELIC_REMOVED",
                "RELIC_TRANSFER_UNVERIFIED", "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                {
                    if (!ReferenceEquals(PlayData.TSavedata, run) || latest.sessionId != before.sessionId ||
                        !ReferenceEquals(run.Inventory, inventory) || !ReferenceEquals(run.Passive_Itembase, equipped) ||
                        slot >= equipped.Count) return false;
                    return install
                        ? ReferenceEquals(equipped[slot], item) && !inventory.Exists(entry => ReferenceEquals(entry, item)) &&
                            equipped.FindAll(entry => ReferenceEquals(entry, item)).Count == 1 &&
                            (replaced == null || inventory.FindAll(entry => ReferenceEquals(entry, replaced)).Count == 1)
                        : equipped[slot] == null && !equipped.Exists(entry => ReferenceEquals(entry, item)) &&
                            inventory.FindAll(entry => ReferenceEquals(entry, item)).Count == 1;
                }, new List<string> { "relic:" + item.itemkey, "slot:" + slot, "transfer:" + (install ? "installed" : "removed") });
        }

        private WorldTriggerResult ExecRelicDisplayClose(WorldSnapshotDto before)
        {
            ArkPartsUI display = WorldStateReader.ResolveActivePopupRoot() as ArkPartsUI;
            if (before.sceneMode != "relic_display" || display == null)
                return WorldTriggerResult.Reject(409, "RELIC_DISPLAY_UNAVAILABLE", "The native relic display is unavailable.", before);

            display.Delete();
            return VerifyTransition(before, "ArkPartsUI.Delete", "RELIC_DISPLAY_CLOSED", "RELIC_DISPLAY_CLOSE_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE", latest => latest.sceneMode == "overworld" &&
                    (display == null || display.Destoryed || !display.isActiveAndEnabled) &&
                    UIManager.inst != null && !UIManager.inst.ArkPartsOn);
        }
    }
}
