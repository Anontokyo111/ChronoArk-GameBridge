using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace ChronoArkGameBridge
{
    internal sealed class CampAnvilActions
    {
        private sealed class ItemIdentity
        {
            internal readonly int value = ++lastItemIdentity;
        }

        private static readonly ConditionalWeakTable<ItemBase, ItemIdentity> ItemIdentities =
            new ConditionalWeakTable<ItemBase, ItemIdentity>();
        private static int lastItemIdentity;

        internal readonly CampAnvilEvent ui;
        internal readonly TempSaveData run;
        internal readonly InventoryManager inventory;
        internal readonly List<ItemBase> bag;
        internal readonly List<ItemBase> materials;
        private readonly int emptyBagSlots;
        private readonly int occupiedMaterials;

        private CampAnvilActions(CampAnvilEvent ui, TempSaveData run, InventoryManager inventory)
        {
            this.ui = ui;
            this.run = run;
            this.inventory = inventory;
            bag = inventory.InventoryItems;
            materials = ui.InventoryItems;
            emptyBagSlots = bag.Count(item => item == null);
            occupiedMaterials = materials.Count(item => item != null);
        }

        internal static CampAnvilActions Read(CampAnvilEvent ui)
        {
            var run = PlayData.TSavedata;
            var inventory = PartyInventory.InvenM;
            if (ui == null || !ui.isActiveAndEnabled || run == null || inventory == null ||
                run.Inventory == null || !ReferenceEquals(run.Inventory, inventory.InventoryItems) ||
                ui.InventoryItems == null || ui.InventoryItems.Count != 2 || ReferenceEquals(run.Inventory, ui.InventoryItems))
                return null;
            return new CampAnvilActions(ui, run, inventory);
        }

        internal static void Describe(CampAnvilEvent ui, List<WorldItemDto> inventory, CampAnvilDto dto)
        {
            CampAnvilActions current = Read(ui);
            dto.stageBlockedReason = current != null ? current.StageBlockedReason() : "Inventory or anvil slots are unavailable.";
            dto.combineBlockedReason = current != null ? current.CombineBlockedReason(dto.materials) : "Inventory or anvil slots are unavailable.";
            if (current == null) return;

            for (int index = 0; index < current.materials.Count; index++)
            {
                ItemBase material = current.materials[index];
                if (material != null) dto.materialInstances.Add(index, Identity(material));
            }
            if (dto.stageBlockedReason == null)
            {
                foreach (WorldItemDto item in inventory)
                {
                    if (current.IsEligibleInventoryItem(item))
                        dto.eligibleInventoryInstances.Add(item.index, Identity(current.bag[item.index]));
                }
                if (dto.eligibleInventoryInstances.Count == 0)
                    dto.stageBlockedReason = "The inventory has no identified, movable equipment or relics eligible for this anvil.";
            }
            dto.canCombine = dto.combineBlockedReason == null;
        }

        internal string StageBlockedReason()
        {
            if (run.AnvilCount <= 0) return "No anvil uses remain.";
            if (occupiedMaterials == 2) return "Both material slots are occupied.";
            if (occupiedMaterials > emptyBagSlots) return "The inventory lacks room to return the staged materials.";
            if (materials.Any(item => item != null && !IsOwnedMaterial(item, ui)))
                return "The staged item is outside the supported equipment or relic recipes.";
            return null;
        }

        internal bool IsEligibleInventoryItem(WorldItemDto visibleItem)
        {
            if (visibleItem == null || !visibleItem.identified || visibleItem.index < 0 || visibleItem.index >= bag.Count)
                return false;
            ItemBase item = bag[visibleItem.index];
            return IsOwnedMaterial(item, inventory) && Occurrences(bag, item) == 1 &&
                Occurrences(materials, item) == 0 &&
                materials.All(staged => staged == null || SameRecipe(staged, item)) && !ui.OnDropSlot(item);
        }

        internal string CombineBlockedReason(List<WorldItemDto> visibleMaterials)
        {
            if (run.AnvilCount <= 0) return "No anvil uses remain.";
            if (occupiedMaterials != 2) return "The anvil needs two matching materials.";
            if (ReferenceEquals(materials[0], materials[1]) ||
                materials.Any(item => !IsOwnedMaterial(item, ui) || Occurrences(bag, item) != 0) ||
                !SameRecipe(materials[0], materials[1]) ||
                visibleMaterials.Count != 2 || visibleMaterials.Any(item => !item.identified))
                return "Use two distinct, identified items of the same recipe owned by the anvil.";
            if (emptyBagSlots < occupiedMaterials) return "The inventory lacks room to return both materials.";
            if (ui.CombineBtn == null || !ui.CombineBtn.isActiveAndEnabled || !ui.CombineBtn.IsInteractable())
                return "The native combine button is unavailable.";
            return null;
        }

        internal static bool SameRecipe(ItemBase first, ItemBase second)
        {
            return (first is Item_Equip && second is Item_Equip) ||
                (first is Item_Passive && second is Item_Passive);
        }

        internal static int ResultCount(bool relicRecipe, bool enhanced)
        {
            return relicRecipe || enhanced ? 4 : 1;
        }

        private static bool IsOwnedMaterial(ItemBase item, InventoryManager manager)
        {
            return SameRecipe(item, item) && ReferenceEquals(item.MyManager, manager) &&
                item.StackCount == 1 && item.MaxStack <= 1 && !item.UnChangeable;
        }

        internal static int Identity(ItemBase item)
        {
            return ItemIdentities.GetValue(item, ignored => new ItemIdentity()).value;
        }

        internal static int Occurrences(IEnumerable<ItemBase> items, ItemBase item)
        {
            return items.Count(other => ReferenceEquals(other, item));
        }

        internal bool ContainersMatch()
        {
            return ReferenceEquals(PlayData.TSavedata, run) && ReferenceEquals(PartyInventory.InvenM, inventory) &&
                ReferenceEquals(run.Inventory, bag) && ReferenceEquals(inventory.InventoryItems, bag) &&
                ui != null && ReferenceEquals(ui.InventoryItems, materials);
        }

        internal static bool MatchSlots(List<ItemBase> actual, ItemBase[] expected)
        {
            if (actual.Count != expected.Length) return false;
            for (int index = 0; index < expected.Length; index++)
            {
                if (!ReferenceEquals(actual[index], expected[index])) return false;
            }
            return true;
        }

        internal static List<ItemBase> ReadOutcomeItems(WorldSnapshotDto snapshot)
        {
            if (snapshot.sceneMode == "reward")
            {
                if (snapshot.rewardDetail == null || snapshot.rewardDetail.items.Count == 0) return null;
                RewardInven result = WorldStateReader.FindActive<RewardInven>();
                if (result == null || result.MyInven == null || result.MyInven.InventoryItems == null) return null;
                var items = result.MyInven.InventoryItems.Where(item => item != null).ToList();
                return items.Count == snapshot.rewardDetail.items.Count ? items : null;
            }
            if (snapshot.sceneMode != "select_item" || snapshot.selectItem == null || snapshot.selectItem.items.Count == 0) return null;
            SelectItemUI selector = WorldStateReader.FindActive<SelectItemUI>();
            if (selector == null) return null;
            var choices = ResultButtons(selector).Select(ResultItem).ToList();
            return choices.Count == snapshot.selectItem.items.Count ? choices : null;
        }

        internal static List<RandomItemBtn> ResultButtons(SelectItemUI selector)
        {
            return selector.GetComponentsInChildren<RandomItemBtn>(false)
                .Where(button => button != null && button.gameObject.activeInHierarchy).ToList();
        }

        internal static ItemBase ResultItem(RandomItemBtn button)
        {
            return button.InventoryItems != null && button.InventoryItems.Count > 0 ? button.InventoryItems[0] : null;
        }

        internal static bool AreNewRecipeResults(List<ItemBase> results, ItemBase[] inputs, ItemBase[] bag, int expectedCount)
        {
            return results != null && results.Count == expectedCount && results.All(item => SameRecipe(inputs[0], item) &&
                Occurrences(results, item) == 1 && Occurrences(inputs, item) == 0 && Occurrences(bag, item) == 0);
        }
    }

    internal sealed partial class WorldActionExecutor
    {
        private SelectItemUI anvilResultSelector;
        private List<ItemBase> anvilResultChoices;
        private RewardInven anvilRelicReward;
        private ItemBase anvilChosenRelic;

        private WorldTriggerResult ExecCampAnvilMaterials(CommandRequest request, WorldSnapshotDto before)
        {
            if (string.IsNullOrEmpty(request.expectedStateHash))
                return WorldTriggerResult.Reject(409, "ANVIL_SNAPSHOT_REQUIRED", "Refresh and use the current world stateHash.", before);
            if (before.sceneMode != "camp_anvil" || before.campAnvil == null ||
                WorldStateReader.FindActive<RewardInven>() != null || WorldStateReader.FindActive<SelectItemUI>() != null)
                return WorldTriggerResult.Reject(409, "ANVIL_NOT_ACTIVE", "The anvil must be the active panel.", before);

            CampAnvilActions current = CampAnvilActions.Read(WorldStateReader.FindActive<CampAnvilEvent>());
            if (current == null)
                return WorldTriggerResult.Reject(409, "ANVIL_CONTAINERS_UNAVAILABLE", "Inventory or anvil slots are unavailable.", before);

            return request.commandType == "camp_anvil_stage"
                ? StageAnvilMaterial(before, request.payload, current) : CombineAnvilMaterials(before, current);
        }

        private static WorldTriggerResult StageAnvilMaterial(WorldSnapshotDto before, CommandPayload payload, CampAnvilActions current)
        {
            if (payload == null || !payload.itemIndex.HasValue)
                return WorldTriggerResult.Reject(400, "MISSING_ITEM_INDEX", "Select an eligible inventory slot.", before);
            int index = payload.itemIndex.Value;
            WorldItemDto visibleItem = before.inventory.Find(item => item.index == index);
            string reason = current.StageBlockedReason();
            int expectedIdentity;
            if (reason != null || !before.campAnvil.eligibleInventoryInstances.TryGetValue(index, out expectedIdentity) ||
                !current.IsEligibleInventoryItem(visibleItem) || CampAnvilActions.Identity(current.bag[index]) != expectedIdentity)
                return WorldTriggerResult.Reject(409, "ANVIL_MATERIAL_UNAVAILABLE", reason ?? "The selected item is no longer eligible.", before);

            ItemBase incoming = current.bag[index];
            ItemBase[] expectedBag = current.bag.ToArray();
            expectedBag[index] = null;
            ItemBase[] expectedMaterials = current.materials.ToArray();
            int target = expectedMaterials[0] == null ? 0 : 1;
            expectedMaterials[target] = incoming;
            int uses = current.run.AnvilCount;
            try { current.ui.MoveItem(incoming); }
            catch (Exception ex) { return AnvilCallFault(before, "ANVIL_MATERIAL_UNVERIFIED", ex); }

            return VerifyTransition(before, "CampAnvilEvent.MoveItem", "ANVIL_MATERIAL_STAGED", "ANVIL_MATERIAL_UNVERIFIED",
                "REVERSIBLE", "REOBSERVE_AND_DECIDE",
                latest => latest.sceneMode == "camp_anvil" && latest.campAnvil != null && current.ContainersMatch() &&
                    current.run.AnvilCount == uses && ReferenceEquals(incoming.MyManager, current.ui) && incoming.StackCount == 1 &&
                    CampAnvilActions.MatchSlots(current.bag, expectedBag) && CampAnvilActions.MatchSlots(current.materials, expectedMaterials),
                new List<string> { "inventory_slot_cleared:" + index, "same_item_staged:" + target, "anvil_uses_unchanged" });
        }

        private WorldTriggerResult CombineAnvilMaterials(WorldSnapshotDto before, CampAnvilActions current)
        {
            string reason = current.CombineBlockedReason(before.campAnvil.materials);
            if (reason != null || !before.campAnvil.canCombine)
                return WorldTriggerResult.Reject(409, "ANVIL_COMBINATION_UNAVAILABLE", reason ?? "Combine is unavailable.", before);

            ItemBase[] inputs = current.materials.ToArray();
            for (int index = 0; index < inputs.Length; index++)
            {
                int expectedIdentity;
                if (!before.campAnvil.materialInstances.TryGetValue(index, out expectedIdentity) ||
                    CampAnvilActions.Identity(inputs[index]) != expectedIdentity)
                    return WorldTriggerResult.Reject(409, "ANVIL_MATERIAL_CHANGED", "The anvil ingredients changed.", before);
            }
            ItemBase[] expectedBag = current.bag.ToArray();
            int uses = current.run.AnvilCount;
            int expectedResultCount = CampAnvilActions.ResultCount(inputs[0] is Item_Passive, current.run.CampAnvilPlus);
            try { current.ui.B1Fuc(); }
            catch (Exception ex) { return AnvilCallFault(before, "ANVIL_COMBINATION_UNVERIFIED", ex); }
            RewardInven openedReward = expectedResultCount == 1 ? WorldStateReader.FindActive<RewardInven>() : null;
            SelectItemUI openedSelector = expectedResultCount > 1 ? WorldStateReader.FindActive<SelectItemUI>() : null;

            return VerifyTransition(before, "CampAnvilEvent.B1Fuc", "ANVIL_COMBINATION_RESULT_OPENED", "ANVIL_COMBINATION_UNVERIFIED",
                "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT",
                latest =>
                {
                    if (!current.ContainersMatch() || current.run.AnvilCount != uses - 1 ||
                        current.materials.Any(item => item != null) || !CampAnvilActions.MatchSlots(current.bag, expectedBag)) return false;
                    if (latest.sceneMode != (expectedResultCount == 1 ? "reward" : "select_item")) return false;
                    if (expectedResultCount == 1 && (openedReward == null ||
                        !ReferenceEquals(WorldStateReader.FindActive<RewardInven>(), openedReward))) return false;
                    if (expectedResultCount > 1 && (openedSelector == null ||
                        !ReferenceEquals(WorldStateReader.FindActive<SelectItemUI>(), openedSelector))) return false;
                    var results = CampAnvilActions.ReadOutcomeItems(latest);
                    if (!CampAnvilActions.AreNewRecipeResults(results, inputs, expectedBag, expectedResultCount)) return false;
                    if (openedSelector != null)
                    {
                        anvilResultSelector = openedSelector;
                        anvilResultChoices = results;
                    }
                    return true;
                },
                new List<string> { "both_exact_inputs_consumed", "anvil_uses_delta:-1", "new_recipe_result_available:" + expectedResultCount });
        }

        private WorldTriggerResult TrySelectItemIntoReward(WorldSnapshotDto before, SelectItemUI selector,
            RandomItemBtn button, int index, string expectedStateHash)
        {
            bool anvilChoice = ReferenceEquals(selector, anvilResultSelector);
            if (!anvilChoice && button.itemClickDel != null) return null;
            ItemBase chosen = CampAnvilActions.ResultItem(button);
            if (!anvilChoice && chosen == null) return null;
            if (string.IsNullOrEmpty(expectedStateHash))
                return WorldTriggerResult.Reject(409, "ITEM_CHOICE_SNAPSHOT_REQUIRED", "Refresh and use the current world stateHash.", before);
            if (before.sceneMode != "select_item" || before.selectItem == null ||
                WorldStateReader.FindActive<RewardInven>() != null)
                return WorldTriggerResult.Reject(409, "ITEM_CHOICE_UNAVAILABLE", "The item chooser must be the active panel.", before);
            int expectedIdentity;
            if (!button.isActiveAndEnabled || !ReferenceEquals(button.Main, selector) ||
                button.itemClickDel != null || chosen == null ||
                !before.selectItem.itemInstances.TryGetValue(index, out expectedIdentity) ||
                CampAnvilActions.Identity(chosen) != expectedIdentity ||
                (anvilChoice && (anvilResultChoices == null || index >= anvilResultChoices.Count ||
                    !ReferenceEquals(anvilResultChoices[index], chosen))))
                return WorldTriggerResult.Reject(409, "ITEM_CHOICE_CHANGED", "The selected option no longer matches the original item.", before);

            string evidence = anvilChoice ? "ANVIL_RESULT_CHOSEN" : "ITEM_CHOICE_REWARD_OPENED";
            string error = anvilChoice ? "ANVIL_RESULT_UNVERIFIED" : "ITEM_CHOICE_REWARD_UNVERIFIED";
            var run = PlayData.TSavedata;
            try { button.OnPointerClick(); }
            catch (Exception ex)
            {
                return WorldTriggerResult.OutcomeUnknown(500, error,
                    "The native item selection may have changed game state: " + ex.GetType().Name, before);
            }
            RewardInven openedReward = WorldStateReader.FindActive<RewardInven>();
            return VerifyTransition(before, "RandomItemBtn.OnPointerClick", evidence, error,
                "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT",
                latest =>
                {
                    if (latest.sessionId != before.sessionId || !ReferenceEquals(PlayData.TSavedata, run) ||
                        latest.sceneMode != "reward" || WindowActive(selector) || openedReward == null ||
                        !ReferenceEquals(WorldStateReader.FindActive<RewardInven>(), openedReward)) return false;
                    List<ItemBase> results = CampAnvilActions.ReadOutcomeItems(latest);
                    if (results == null || results.Count != 1 || !ReferenceEquals(results[0], chosen)) return false;
                    if (anvilChoice)
                    {
                        if (chosen is Item_Passive)
                        {
                            anvilRelicReward = openedReward;
                            anvilChosenRelic = chosen;
                        }
                        anvilResultSelector = null;
                        anvilResultChoices = null;
                    }
                    return true;
                },
                new List<string> { "same_item_in_reward_panel", "item_selector_closed" });
        }

        private WorldTriggerResult TryClaimAnvilRelic(WorldSnapshotDto before, int? index, bool claimAll)
        {
            var reward = WorldStateReader.FindActive<RewardInven>();
            if (reward == null || !ReferenceEquals(reward, anvilRelicReward)) return null;
            var chosen = anvilChosenRelic;
            var run = PlayData.TSavedata;
            var inventory = PartyInventory.InvenM;
            var slots = reward.MyInven != null ? reward.MyInven.InventoryItems : null;
            if (before.sceneMode != "reward" || chosen == null || slots == null || !slots.Contains(chosen) ||
                slots.Count(item => item != null) != 1 ||
                (!claimAll && (!index.HasValue || index.Value != slots.IndexOf(chosen))) ||
                run == null || inventory == null || run.Inventory == null ||
                !ReferenceEquals(run.Inventory, inventory.InventoryItems) ||
                CampAnvilActions.Occurrences(run.Inventory, chosen) != 0 ||
                !run.Inventory.Exists(item => item == null))
                return WorldTriggerResult.Reject(409, "ANVIL_RELIC_CLAIM_UNAVAILABLE",
                    "The chosen relic must still be in its reward window and the inventory needs a free slot.", before);

            var bag = run.Inventory;
            var expected = bag.ToArray();
            expected[Array.IndexOf(expected, null)] = chosen;
            try
            {
                if (claimAll) routePrimitives.InvokeRewardClaimAllRaw();
                else if (inventory.AddNewItem(chosen)) reward.MyInven.DelItem(index.Value);
            }
            catch (Exception ex) { return AnvilCallFault(before, "ANVIL_RELIC_DELIVERY_UNVERIFIED", ex); }

            return VerifyTransition(before, "RewardInven", "ANVIL_RELIC_DELIVERED", "ANVIL_RELIC_DELIVERY_UNVERIFIED",
                "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", latest =>
                {
                    if (!ReferenceEquals(PlayData.TSavedata, run) || !ReferenceEquals(run.Inventory, bag) ||
                        !ReferenceEquals(chosen.MyManager, inventory) ||
                        !CampAnvilActions.MatchSlots(bag, expected) || slots.Any(item => item != null) ||
                        (claimAll && WindowActive(reward))) return false;
                    anvilRelicReward = null;
                    anvilChosenRelic = null;
                    return true;
                }, new List<string> { "exact_selected_relic_delivered", "reward_slot_cleared" });
        }

        private static WorldTriggerResult AnvilCallFault(WorldSnapshotDto before, string code, Exception error)
        {
            return WorldTriggerResult.OutcomeUnknown(500, code, "The native anvil operation may have changed game state: " + error.GetType().Name, before);
        }
    }
}
