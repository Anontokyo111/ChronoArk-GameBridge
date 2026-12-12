using System.Collections.Generic;
using ChronoArkGameBridge;

public static partial class CommandExecutorDynamicTests
{
    private static void Test_MapEventRewardRequiresBoundPanel()
    {
        var snapshot = new WorldSnapshotDto
        {
            stateHash = "map-event-world",
            sceneMode = "reward",
            rewardDetail = new RewardStateDto()
        };
        Assert(WorldActionExecutor.EvaluateMapEventReward(snapshot, true, "walking") == null,
            "an incomplete reward snapshot cannot settle");
        snapshot.rewardDetail.itemCount = 1;
        Assert(WorldActionExecutor.EvaluateMapEventReward(snapshot, false, "walking") == null,
            "an unrelated reward cannot settle");
        var result = WorldActionExecutor.EvaluateMapEventReward(snapshot, true, "walking");
        Assert(result != null && result.ok && result.evidenceType == "MAP_EVENT_REWARD_READY",
            "the bound reward confirms that the panel opened");
    }

    private static void Test_ItemEventChooserReceipt()
    {
        var snapshot = new WorldSnapshotDto { stateHash = "item-event-world", sceneMode = "select_item", selectItem = new SelectItemStateDto() };
        snapshot.selectItem.items.Add(new WorldItemDto { index = 0, name = "Equipment" });
        Assert(!WorldActionExecutor.EvaluateItemEventChooser(snapshot, false, true, "walking").done,
            "a partially read selector remains pending");
        snapshot.selectItem.itemInstances[0] = 1;
        Assert(!WorldActionExecutor.EvaluateItemEventChooser(snapshot, true, false, "walking").ok,
            "an unrelated or earlier chooser cannot confirm an interaction");
        snapshot.stateHash = "hash_err";
        Assert(!WorldActionExecutor.EvaluateItemEventChooser(snapshot, true, true, "walking").ok,
            "an invalid world snapshot cannot confirm an interaction");
        snapshot.stateHash = "item-event-world";
        var result = WorldActionExecutor.EvaluateItemEventChooser(snapshot, false, true, "walking");
        Assert(result.ok && result.evidenceType == "LOCOMOTION_ITEM_EVENT_CHOOSER_OPENED",
            "the bound readable scene confirms a chest chooser");
    }

    private static void Test_CampAnvilRelicRecipe()
    {
        var a = Blank<Item_Passive>();
        var b = Blank<Item_Passive>();
        var old = Blank<Item_Passive>();
        ItemBase[] inputs = { a, b };
        ItemBase[] bag = { old, null };
        var choices = new List<ItemBase> { Blank<Item_Passive>(), Blank<Item_Passive>(),
            Blank<Item_Passive>(), Blank<Item_Passive>() };

        Assert(CampAnvilActions.SameRecipe(a, b) && !CampAnvilActions.SameRecipe(a, Blank<Item_Equip>()),
            "a relic may be staged alongside another relic; mixed recipes are refused");
        Assert(CampAnvilActions.ResultCount(true, false) == 4 && CampAnvilActions.ResultCount(true, true) == 4 &&
            CampAnvilActions.ResultCount(false, false) == 1, "native relic recipe always has four choices");
        Assert(CampAnvilActions.AreNewRecipeResults(choices, inputs, bag, 4), "all four exact new relic references");
        var selected = choices[3];
        choices[3] = choices[0];
        Assert(!CampAnvilActions.AreNewRecipeResults(choices, inputs, bag, 4), "duplicate result reference refused");
        choices[3] = a;
        Assert(!CampAnvilActions.AreNewRecipeResults(choices, inputs, bag, 4), "consumed material cannot be a result");
        choices[3] = old;
        Assert(!CampAnvilActions.AreNewRecipeResults(choices, inputs, bag, 4), "existing bag relic cannot be a result");
        choices[3] = Blank<Item_Equip>();
        Assert(!CampAnvilActions.AreNewRecipeResults(choices, inputs, bag, 4), "wrong result recipe refused");
        Assert(CampAnvilActions.MatchSlots(new List<ItemBase> { old, selected }, new[] { old, selected }) &&
            !CampAnvilActions.MatchSlots(new List<ItemBase> { old, b }, new[] { old, selected }),
            "delivery requires the exact selected relic in the destination slot");
    }

    private static void Test_CampAnvilIdentityEvidence()
    {
        var input = new Item_Equip { itemkey = "equipment" };
        var anotherInput = new Item_Equip { itemkey = "another" };
        var existing = new Item_Equip { itemkey = "equipment" };
        var output = new Item_Equip { itemkey = "equipment" };
        ItemBase[] expectedBag = { existing, null };
        ItemBase[] inputs = { input, anotherInput };

        Assert(CampAnvilActions.Identity(input) == CampAnvilActions.Identity(input), "stable identity across snapshots");
        Assert(CampAnvilActions.Identity(input) != CampAnvilActions.Identity(existing), "same-key equipment has distinct identities");
        Assert(CampAnvilActions.MatchSlots(new List<ItemBase> { existing, null }, expectedBag), "slot check accepts same reference");
        Assert(!CampAnvilActions.MatchSlots(new List<ItemBase> { output, null }, expectedBag), "slot check rejects a same-key replacement");
        Assert(CampAnvilActions.AreNewRecipeResults(new List<ItemBase> { output }, inputs, expectedBag, 1), "new equipment accepted");
        Assert(!CampAnvilActions.AreNewRecipeResults(new List<ItemBase> { input }, inputs, expectedBag, 1), "consumed input rejected as reward");
        Assert(!CampAnvilActions.AreNewRecipeResults(new List<ItemBase> { existing }, inputs, expectedBag, 1), "existing bag item rejected as reward");
        Assert(!CampAnvilActions.AreNewRecipeResults(new List<ItemBase> { output, output }, inputs, expectedBag, 2), "duplicate references rejected");
        Assert(!CampAnvilActions.AreNewRecipeResults(new List<ItemBase> { output }, inputs, expectedBag, 4), "partial enhanced-anvil choices rejected");

        var chooser = new WorldSnapshotDto { sceneMode = "select_item", selectItem = new SelectItemStateDto() };
        chooser.selectItem.items.Add(new WorldItemDto { index = 0, key = existing.itemkey, name = "Same equipment" });
        chooser.selectItem.itemInstances[0] = CampAnvilActions.Identity(existing);
        Assert(!StateSerializer.SerializeObject(chooser).Contains("itemInstances"), "raw snapshot omits native slot identities");
        string hash = WorldStateReader.ComputeWorldStateHash(chooser);
        chooser.selectItem.itemInstances[0] = CampAnvilActions.Identity(output);
        Assert(WorldStateReader.ComputeWorldStateHash(chooser) != hash, "an identical-looking replacement invalidates the chooser snapshot");
    }
}
