using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using GameDataEditor;
using Result = ChronoArkGameBridge.WorldActionExecutor.WorldTriggerResult;

namespace ChronoArkGameBridge
{
    internal sealed class MidasScrollDto
    {
        public string modalSessionId;
        public int sourceItemIndex;
        public string prompt;
        public List<MidasTargetDto> targets = new List<MidasTargetDto>();
    }

    internal sealed class MidasTargetDto
    {
        public string modalOptionId;
        public int? itemIndex, charIndex, equipSlot, appearance;
        public string name;
        public int stackCount;
    }

    // This scroll invokes UI_Midas.ItemUse immediately, unlike the field statue.
    internal static class MidasScrollActions
    {
        internal const string Select = "midas_scroll_select";

        private sealed class Binding
        {
            internal readonly string token = Guid.NewGuid().ToString("N");
            internal readonly ConditionalWeakTable<ItemBase, string> options = new ConditionalWeakTable<ItemBase, string>();
            internal ItemBase scroll;
            internal string Id(ItemBase item) { return options.GetValue(item, _ => Guid.NewGuid().ToString("N")); }
        }

        private static readonly ConditionalWeakTable<UI_Midas, Binding> bindings =
            new ConditionalWeakTable<UI_Midas, Binding>();

        internal static bool Allowed(string key, bool special)
        {
            return !special && !string.IsNullOrEmpty(key) && key != GDEItemKeys.Item_Active_LucysNecklace &&
                key != GDEItemKeys.Item_Active_LucysNecklace2 && key != GDEItemKeys.Item_Active_LucysNecklace3 &&
                key != GDEItemKeys.Item_Active_LucysNecklace4 && key != GDEItemKeys.Item_Scroll_Scroll_Midas &&
                key != GDEItemKeys.Item_Consume_Ilya_PassiveConsume;
        }

        private static bool CanDelete(ItemBase item, List<ItemBase> items, int index)
        {
            var manager = item != null ? item.MyManager : null;
            return manager != null && items != null && item.StackCount > 0 &&
                ReferenceEquals(manager.InventoryItems, items) && index >= 0 && index < items.Count &&
                ReferenceEquals(items[index], item) && items.Count(entry => ReferenceEquals(entry, item)) == 1;
        }

        private static Binding Read(UI_Midas ui, TempSaveData run, out int index)
        {
            index = -1;
            if (ui == null || ui.Destoryed || ui.DontDestroy || !ui.isActiveAndEnabled ||
                !ReferenceEquals(UIManager.NowActiveUI, ui) || BattleSystem.instance != null ||
                FieldSystem.instance == null || FieldSystem.instance.BattleStartFlag ||
                WorldStateReader.FindActive<RewardInven>() != null) return null;
            var source = ScrollItemSlots.Source(ui.UseItem, GDEItemKeys.Item_Scroll_Scroll_Midas, run, out index);
            var manager = PartyInventory.InvenM;
            if (source == null || !WorldStateReader.ReadItem(source, "inventory", index, run).identified ||
                manager == null || manager.Nomanager || manager.Align == null || manager.Align.transform.childCount <= index ||
                !ReferenceEquals(manager.InventoryItems, run.Inventory) || !CanDelete(source, run.Inventory, index))
                return null;
            var current = bindings.GetValue(ui, _ => new Binding { scroll = source });
            return ReferenceEquals(current.scroll, source) ? current : null;
        }

        private static IEnumerable<ScrollItemSlots.Target> Candidates(UI_Midas ui, TempSaveData run, Binding binding)
        {
            foreach (var target in ScrollItemSlots.Targets(ui, ui.Inven, ui.Equip, run, binding.scroll))
            {
                var view = target.control.MyManager;
                if (view == null || view is ActiveInventory || !view.ItemView ||
                    !ReferenceEquals(view.UseScript, ui) || !ReferenceEquals(view.InventoryItems, target.items) ||
                    target.control.MySlot == null || target.control.MySlot.Number != target.index) continue;
                var hook = view.GetType().GetMethod("UseScriptFunc", new[] { typeof(ItemObject) });
                if (hook == null || hook.DeclaringType != typeof(InventoryManager)) continue;
                var item = target.control.Item;
                var active = item as Item_Active;
                if (!CanDelete(item, target.items, target.index) ||
                    !Allowed(item.itemkey, active != null && (active.Data == null || active.Data.Special))) continue;
                if (item is Item_Equip && target.publicItem.equipLocked != false) continue;
                yield return target;
            }
        }

        internal static void Publish(WorldSnapshotDto snapshot, UI_Midas ui)
        {
            int index;
            var run = PlayData.TSavedata;
            var binding = Read(ui, run, out index);
            if (binding == null) return;
            var view = new MidasScrollDto
            {
                sourceItemIndex = index, modalSessionId = binding.token,
                prompt = ui.Text != null && ui.Text.isActiveAndEnabled ? WorldStateReader.Clean(ui.Text.text) : null
            };
            var art = new List<UnityEngine.Sprite>();
            foreach (var t in Candidates(ui, run, binding))
            {
                var option = new MidasTargetDto
                {
                    name = t.publicItem.name, stackCount = t.publicItem.stackCount, modalOptionId = binding.Id(t.control.Item),
                    charIndex = t.character, equipSlot = t.character.HasValue ? (int?)t.index : null,
                    itemIndex = t.character.HasValue ? (int?)null : t.index,
                    appearance = WorldStateReader.ReadVisibleArtwork(t.control.IconImage, art)
                };
                var payload = new Dictionary<string, object>
                    { { "modalSessionId", binding.token }, { "modalOptionId", option.modalOptionId } };
                if (t.character.HasValue)
                {
                    payload.Add("charIndex", t.character.Value);
                    payload.Add("equipSlot", t.index);
                }
                else payload.Add("itemIndex", t.index);
                view.targets.Add(option);
                snapshot.availableWorldActions.Add(WorldStateReader.MakeAction(Select, option.name,
                    "Permanently consume one item and one scroll to open a gold reward.", payload));
            }
            snapshot.midasScroll = view;
        }

        internal static bool Offered(MidasScrollDto view, CommandPayload p)
        {
            return view != null && p != null && !string.IsNullOrEmpty(view.modalSessionId) &&
                p.modalSessionId == view.modalSessionId && !string.IsNullOrEmpty(p.modalOptionId) &&
                (p.itemIndex.HasValue ? p.itemIndex >= 0 && !p.charIndex.HasValue && !p.equipSlot.HasValue :
                    p.charIndex >= 0 && p.equipSlot >= 0) &&
                view.targets.Any(t => t.modalOptionId == p.modalOptionId && t.itemIndex == p.itemIndex &&
                    t.charIndex == p.charIndex && t.equipSlot == p.equipSlot);
        }

        internal static Result Execute(WorldSnapshotDto before, CommandPayload p, string hash)
        {
            if (!WorldStateReader.IsPopupSnapshot(before, "UI_Midas") ||
                !WorldStateReader.IsValidStateHash(hash) || before.stateHash != hash || !Offered(before.midasScroll, p))
                return Result.Reject(409, "MIDAS_TARGET_STALE", "Use a selection from the current scroll window.", before);

            var ui = WorldStateReader.ResolveActivePopupRoot() as UI_Midas;
            var run = PlayData.TSavedata;
            var field = FieldSystem.instance;
            int sourceIndex;
            var binding = Read(ui, run, out sourceIndex);
            if (binding == null || binding.token != p.modalSessionId || sourceIndex != before.midasScroll.sourceItemIndex ||
                (ItemObject.itemBeingDragged != null && ItemObject.itemBeingDragged.DragItemData != null))
                return Result.Reject(409, "MIDAS_WINDOW_STALE", "The original scroll is no longer available.", before);

            var target = Candidates(ui, run, binding).FirstOrDefault(t => t.character == p.charIndex &&
                t.index == (p.itemIndex ?? p.equipSlot) && binding.Id(t.control.Item) == p.modalOptionId);
            if (target == null)
                return Result.Reject(409, "MIDAS_TARGET_STALE", "The selected item is no longer available.", before);
            var inventory = run.Inventory;
            var owner = target.character.HasValue ? run.Party[target.character.Value] : null;
            var selected = target.control.Item;
            int scrollCount = binding.scroll.StackCount, itemCount = selected.StackCount;
            int price = selected.Price();
            if (price <= 0)
                return Result.Reject(409, "MIDAS_TARGET_UNAVAILABLE", "The selected item cannot produce a gold reward.", before);
            RewardInven opened;
            try
            {
                ui.ItemUse(target.control);
                // A scroll passive can independently open a second gold reward.
                opened = WorldActionExecutor.SingleActiveReward();
            }
            catch (Exception e)
            {
                return Result.OutcomeUnknown(500, "MIDAS_UNVERIFIED", "Conversion raised " + e.GetType().Name + ".", before);
            }
            return WorldActionExecutor.VerifyTransition(before, "UI_Midas.ItemUse", "MIDAS_GOLD_REWARD_READY",
                "MIDAS_UNVERIFIED", "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                {
                    if (latest.sessionId != before.sessionId || latest.sceneMode != "reward" ||
                        (ui != null && !ui.Destoryed && ui.isActiveAndEnabled) ||
                        !ReferenceEquals(run, PlayData.TSavedata) || !ReferenceEquals(field, FieldSystem.instance) ||
                        !ReferenceEquals(inventory, run.Inventory) || opened == null ||
                        !ReferenceEquals(opened, WorldActionExecutor.SingleActiveReward()) || opened.MyInven == null ||
                        latest.rewardDetail == null || latest.rewardDetail.itemCount != 1) return false;
                    if (owner != null && (run.Party == null || target.character.Value >= run.Party.Count ||
                        !ReferenceEquals(owner, run.Party[target.character.Value]) || !ReferenceEquals(owner.Equip, target.items))) return false;
                    var rewards = opened.MyInven.InventoryItems;
                    return WorldActionExecutor.MapInventoryItemConsumed(inventory, sourceIndex, binding.scroll, scrollCount) &&
                        WorldActionExecutor.MapInventoryItemConsumed(target.items, target.index, selected, itemCount) &&
                        SingleGoldReward(rewards, price);
                }, new List<string> { "scroll_consumed:1", "target_consumed:1", "gold_reward_ready" });
        }

        internal static bool SingleGoldReward(List<ItemBase> items, int price)
        {
            if (items == null || price <= 0) return false;
            var actual = items.FindAll(item => item != null);
            return actual.Count == 1 && actual[0].itemkey == GDEItemKeys.Item_Misc_Gold && actual[0].StackCount == price;
        }
    }
}
