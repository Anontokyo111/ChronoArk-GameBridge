using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using GameDataEditor;
using Result = ChronoArkGameBridge.WorldActionExecutor.WorldTriggerResult;

namespace ChronoArkGameBridge
{
    internal sealed class CampItemsDto
    {
        public string modalSessionId;
        public List<CampItemTargetDto> targets = new List<CampItemTargetDto>();
    }

    internal sealed class CampItemTargetDto
    {
        public string modalOptionId, name;
        public int itemIndex, stackCount;
    }

    internal static class CampItemActions
    {
        internal const string Select = "camp_item_select";
        private static readonly ConditionalWeakTable<object, string> ids = new ConditionalWeakTable<object, string>();
        private static string Id(object instance) { return ids.GetValue(instance, _ => Guid.NewGuid().ToString("N")); }

        private static bool Ready(UI_Camp ui, TempSaveData run)
        {
            return ui != null && !ui.Destoryed && ui.isActiveAndEnabled && ui.Main != null &&
                ui.Inven != null && ui.Inven.InventoryItems != null && run != null && run.Inventory != null &&
                ui.Inven.InventoryItems.Count == run.Inventory.Count && ReferenceEquals(UIManager.NowActiveUI, ui) &&
                BattleSystem.instance == null && FieldSystem.instance != null && !FieldSystem.instance.BattleStartFlag;
        }

        private static IEnumerable<ScrollItemSlots.Target> Options(UI_Camp ui, TempSaveData run)
        {
            foreach (var slot in ScrollItemSlots.Targets(ui, ui.Inven, null, run, null))
            {
                var item = slot.control.Item;
                var key = item.itemkey;
                // The fire displays a shallow copy. UI_Camp.Delete refreshes the party
                // manager before ItemUse resolves item.MyManager for the native debit.
                var party = PartyInventory.InvenM;
                if (item.StackCount <= 0 || party == null || party.Nomanager ||
                    !ReferenceEquals(party.InventoryItems, run.Inventory) ||
                    (!ReferenceEquals(item.MyManager, ui.Inven) && !ReferenceEquals(item.MyManager, party)) ||
                    run.Inventory.Count(x => ReferenceEquals(x, item)) != 1) continue;
                if (item is Item_Scroll || key == GDEItemKeys.Item_Consume_Bread ||
                    key == GDEItemKeys.Item_Consume_GoldenBread || key == GDEItemKeys.Item_Consume_Herb ||
                    key == GDEItemKeys.Item_Consume_GoldenApple || key == GDEItemKeys.Item_Misc_Item_Skill ||
                    ((key == GDEItemKeys.Item_Equip_SweetPotato || key == GDEItemKeys.Item_Equip_SweetPotato_0) &&
                     slot.publicItem.equipLocked == false && ui.Main.MainCampScript != null &&
                     ui.Main.MainCampScript.Save != null && !ui.Main.MainCampScript.SweetPotato))
                    yield return slot;
            }
        }

        internal static void Publish(WorldSnapshotDto snapshot, UI_Camp ui)
        {
            var run = PlayData.TSavedata;
            if (!Ready(ui, run)) return;
            var view = snapshot.campItems = new CampItemsDto { modalSessionId = Id(ui) };
            foreach (var slot in Options(ui, run))
            {
                var target = new CampItemTargetDto { modalOptionId = Id(slot.control.Item), itemIndex = slot.index,
                    name = slot.publicItem.name, stackCount = slot.publicItem.stackCount };
                view.targets.Add(target);
                snapshot.availableWorldActions.Add(WorldStateReader.MakeAction(Select, "Use at camp: " + target.name,
                    "Consume one item immediately at this fire.", new Dictionary<string, object> {
                        { "modalSessionId", view.modalSessionId }, { "modalOptionId", target.modalOptionId },
                        { "itemIndex", slot.index } }));
            }
        }

        internal static bool Offered(CampItemsDto view, CommandPayload p)
        {
            return view != null && p != null && !string.IsNullOrEmpty(p.modalSessionId) &&
                view.modalSessionId == p.modalSessionId && !string.IsNullOrEmpty(p.modalOptionId) &&
                p.itemIndex >= 0 && view.targets.Any(t => t.modalOptionId == p.modalOptionId &&
                    t.itemIndex == p.itemIndex && t.stackCount > 0);
        }

        internal static Result Execute(WorldSnapshotDto before, CommandPayload p, string hash)
        {
            var ui = WorldStateReader.ResolveActivePopupRoot() as UI_Camp;
            var run = PlayData.TSavedata;
            if (!WorldStateReader.IsPopupSnapshot(before, "UI_Camp") || !WorldStateReader.IsValidStateHash(hash) ||
                before.stateHash != hash || !Offered(before.campItems, p) || !Ready(ui, run) || Id(ui) != p.modalSessionId ||
                run.UseItemKeys == null || (ItemObject.itemBeingDragged != null && ItemObject.itemBeingDragged.DragItemData != null))
                return Result.Reject(409, "CAMP_ITEM_STALE", "Read the current fire panel.", before);
            var slot = Options(ui, run).FirstOrDefault(t => t.index == p.itemIndex && Id(t.control.Item) == p.modalOptionId);
            if (slot == null || !before.campItems.targets.Any(t => t.modalOptionId == p.modalOptionId &&
                t.stackCount == slot.control.Item.StackCount))
                return Result.Reject(409, "CAMP_ITEM_STALE", "The camp item changed.", before);
            var owner = ui.Main;
            var inventory = run.Inventory;
            var item = slot.control.Item;
            var key = item.itemkey;
            int count = item.StackCount, used = run.UseItemKeys.Count;
            try { ui.ItemUse(slot.control); }
            catch (Exception e)
            {
                return Result.OutcomeUnknown(500, "CAMP_ITEM_UNVERIFIED", "Camp use raised " + e.GetType().Name, before);
            }
            return WorldActionExecutor.VerifyTransition(before, "UI_Camp.ItemUse", "CAMP_ITEM_CONSUMED",
                "CAMP_ITEM_UNVERIFIED", "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                {
                    var next = WorldStateReader.ResolveActivePopupRoot() as UI_Camp;
                    return latest != null && latest.sessionId == before.sessionId && ReferenceEquals(run, PlayData.TSavedata) &&
                        Ready(next, run) && latest.campItems != null && latest.campItems.modalSessionId == Id(next) &&
                        WorldActionExecutor.IsCampItemPanelObserved(latest, owner, ui, next, next.Main) &&
                        ReferenceEquals(inventory, run.Inventory) && run.UseItemKeys.Count == used + 1 &&
                        run.UseItemKeys[used] == key && WorldActionExecutor.MapInventoryItemConsumed(inventory, slot.index, item, count);
                }, new List<string> { "camp_item_consumed:1", "camp_panel_reopened" });
        }
    }
}
