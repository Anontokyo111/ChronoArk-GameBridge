using System.Collections.Generic;
using System.Linq;
using ChronoArkGameBridge;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Master = ChronoArkGameBridge.EndgameTrueEndingActions;
using Progress = ChronoArkGameBridge.WorldActionExecutor.DialogueProgressSnapshot;
using Button = UnityEngine.UI.Button;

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
        WorldWalkAndEquipPurityTests.RunAll(Run);
        Run("WorldEndgameAudit_NativeIL_StoryRoastMarketDialogue", TestWorldAuditNativeIL);
        Run("WorldEndgameAudit_W02_StoryOnly2AndMainDialogue", TestMasterStoryDestination);
        Run("WorldEndgameAudit_W02_SecondBattleRequiresNewMapAndCallback", TestMasterStoryBattle);
        Run("WorldEndgameAudit_W05_SweetPotatoToFirstUpgrade", () => TestCampRoast("SweetPotato", "SweetPotato_0"));
        Run("WorldEndgameAudit_W05_FirstUpgradeToSecond", () => TestCampRoast("SweetPotato_0", "SweetPotato_1"));
        Run("WorldEndgameAudit_W05_RejectUnboundRewardOrModifiers", TestCampRoastRewardBinding);
        Run("WorldEndgameAudit_W05_OrdinaryItemStillRequiresReopen", TestCampOrdinaryItem);
        Run("WorldEndgameAudit_W08_CharSkillCostsThree", () => TestMarketOption(0, 3));
        Run("WorldEndgameAudit_W08_LucySkillCostsThree", () => TestMarketOption(1, 3));
        Run("WorldEndgameAudit_W08_EnforceCostsOne", () => TestMarketOption(2, 1));
        Run("WorldEndgameAudit_W09_IgnoredClicksNeverDispatch", TestDialogueIgnoredClicks);
        Run("WorldEndgameAudit_W09_NaturalFinishNeedsFastTextAndDelay", TestDialoguePrintWitness);
        Run("WorldEndgameAudit_W09_CompletedProtectedLineCanAdvance", TestDialogueCompletedLine);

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

    private static void TestWorldAuditNativeIL()
    {
        // Inspect the runner's copy of Assembly-CSharp without invoking Unity or the callbacks.
        using (var assembly = AssemblyDefinition.ReadAssembly(typeof(UI_Camp).Assembly.Location))
        {
            var module = assembly.MainModule;
            System.Func<string, string, List<Instruction>> body = (type, method) =>
                module.GetType(type).Methods.Single(m => m.Name == method).Body.Instructions.ToList();
            System.Func<Instruction, string> member = i => i.Operand is MemberReference
                ? ((MemberReference)i.Operand).Name : null;
            var move = module.GetType("MasterSDMap3").NestedTypes.Single(t => t.Name.StartsWith("<MasterStoryStart>"));
            Assert(body(move.FullName, "MoveNext").Any(i => member(i) == "GoMasterFinal3DMap_2") &&
                body("MasterMapFinal_StoryOnly2", "Start").Any(i => member(i) == "MainDialogue"), "third SD story destination");
            var battle = body("MasterMapFinal_StoryOnly2", "EndBattleStart");
            Assert(battle.Any(i => member(i) == "EnemyQueue_" + Master.FinalStoryQueue) &&
                battle.Any(i => i.OpCode == OpCodes.Ldftn && member(i) == "BattleAfterDialogue") &&
                battle.Any(i => i.OpCode == OpCodes.Stfld && member(i) == "BattleAfterDelegate"), "second battle owner");

            var use = body("UI_Camp", "ItemUse");
            Assert(use.Where(i => i.OpCode == OpCodes.Ldsfld && member(i).StartsWith("Item_Equip_SweetPotato"))
                .Select(member).SequenceEqual(new[] { "Item_Equip_SweetPotato", "Item_Equip_SweetPotato_0",
                    "Item_Equip_SweetPotato_0", "Item_Equip_SweetPotato_1" }), "two native roast recipes");
            foreach (var field in new[] { "Enchant", "Curse", "_Isidentify" })
                Assert(use.Count(i => i.OpCode == OpCodes.Stfld && member(i) == field) == 2, "roast copies " + field);
            Assert(use.Count(i => member(i) == "Reward") == 2 && use.Count(i => member(i) == "set_SweetPotato") == 2 &&
                use.Where(i => new[] { "UseItemKeys", "DelItem", "CampButton" }.Contains(member(i))).Select(member)
                    .SequenceEqual(new[] { "UseItemKeys", "DelItem", "CampButton" }), "roast reward and debit");

            foreach (var method in new[] { "CharSkillAdd", "LucySkillAdd", "UseButton3" })
            {
                var check = body("RE_BlackMarket", method).First(i => member(i) == "get_Soul").Next;
                Assert(check.OpCode == (method == "UseButton3" ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_3) &&
                    (check.Next.OpCode == OpCodes.Blt_S || check.Next.OpCode == OpCodes.Blt), "soul threshold " + method);
            }
            var click = body("DialogueUI", "NextClick");
            var fast = click.Single(i => i.OpCode == OpCodes.Stfld && member(i) == "FastText");
            Assert(click.TakeWhile(i => i != fast).Any(i => i.OpCode == OpCodes.Ldfld && member(i) == "KeyDelayB") &&
                click.TakeWhile(i => i != fast).Any(i => member(i) == "NoSkip") &&
                click.TakeWhile(i => i != fast).Any(i => i.Operand as string == "[end]") &&
                click.SkipWhile(i => i != fast).Any(i => i.OpCode == OpCodes.Stfld && member(i) == "KeyDelayB"),
                "NextClick printing guards and synchronous acknowledgement");
            var printing = module.GetType("DialogueUI").NestedTypes.Single(t => t.Name.StartsWith("<Printing>"));
            Assert(body(printing.FullName, "MoveNext").Any(i => member(i) == "Wait") &&
                body("DialogueUI", "Wait").Any(i => member(i) == "NowPrinting" && i.OpCode == OpCodes.Stfld &&
                    i.Previous.OpCode == OpCodes.Ldc_I4_0), "printing can finish without NextClick");
        }
    }

    private static void TestMasterStoryDestination()
    {
        const string key = "MasterMap3";
        Assert(Master.ClassifyMasterScene(key, typeof(MasterMapFinal_StoryOnly2)) == Master.MasterScene.Cutscene &&
            Master.ClassifyMasterScene(key, typeof(MasterSDMap3)) == Master.MasterScene.Walkable, "third SD and story share a key");
        Assert(Master.ClassifyMasterScene(key, typeof(MasterFinalMap_Dialogue_LastBattleAfter)) == Master.MasterScene.Loading &&
            Master.ClassifyMasterScene("MasterMap2", typeof(MasterMapFinal_StoryOnly2)) == Master.MasterScene.Loading &&
            Master.ClassifyMasterScene(key, typeof(MasterMapFinal_StoryOnly3)) == Master.MasterScene.Loading,
            "a different story component cannot bind this transition");
        var owner = Blank<MasterMapFinal_StoryOnly2>();
        owner.MainDialogue = Blank<Dialogue>();
        var before = new EndgameFrame { Session = "sd", Run = new object(), Map = new object(), MapKey = key, Sequence = 1 };
        var binding = new EndgameFrameBinding(before);
        var after = new EndgameFrame { Session = before.Session, Run = before.Run, MapKey = key, Sequence = 2, Map = new object() };
        foreach (string scene in new[] { "master_cutscene", "dialogue" })
        {
            bool bound = Master.ProgramMasterStoryBound(key, owner, scene, scene == "dialogue" ? owner.MainDialogue : null);
            Assert(Master.EvaluateProgramMaster(binding, after, scene, null, bound, true).evidenceType ==
                "PROGRAM_MASTER_STORY_STARTED", "expected " + scene);
        }
        Assert(!Master.ProgramMasterStoryBound(key, owner, "dialogue", Blank<Dialogue>()) &&
            !Master.ProgramMasterStoryBound("MasterMap2", owner, "dialogue", owner.MainDialogue) &&
            !Master.ProgramMasterStoryBound(key, Blank<MasterMapFinal_StoryOnly2>(), "dialogue", null),
            "foreign or missing MainDialogue and wrong map key");
        Assert(!Master.EvaluateProgramMaster(binding, after, "dialogue", null, false, false).done &&
            !Master.EvaluateProgramMaster(binding, after, "event", null, true, true).ok, "unbound dialogue or unrelated scene");
        after.Map = before.Map;
        Assert(!Master.EvaluateProgramMaster(binding, after, "master_cutscene", null, true, true).ok, "old map");
    }

    private static void TestMasterStoryBattle()
    {
        var owner = Blank<MasterMapFinal_StoryOnly2>();
        var callback = new System.Action(owner.BattleAfterDialogue);
        var queue = Master.BoundProgramMasterQueue(Master.FinalStoryQueue, owner, callback);
        Assert(queue == Master.FinalStoryQueue &&
            Master.BoundProgramMasterQueue(queue, Blank<MasterMapFinal_StoryOnly2>(), callback) == null &&
            Master.BoundProgramMasterQueue(queue, owner, new System.Action(owner.EndBattleStart)) == null &&
            Master.BoundProgramMasterQueue(Master.MasterQueue, owner, callback) == null, "exact native story battle callback");
        var before = new EndgameFrame { Session = "sd", Run = new object(), Map = new object(), MapKey = "MasterMap3" };
        var binding = new EndgameFrameBinding(before);
        var after = new EndgameFrame { Session = before.Session, Run = before.Run, MapKey = before.MapKey, Sequence = 1, Map = before.Map };
        var sd = Blank<MasterSDMap3>();
        var original = System.Delegate.CreateDelegate(typeof(System.Action), sd, "BattleAfterDel");
        string first = Master.BoundProgramMasterQueue(Master.MasterQueue, sd, original);
        Assert(Master.EvaluateProgramMaster(binding, after, "battle", first, false, true).ok &&
            !Master.EvaluateProgramMaster(binding, after, "battle", queue, true, true).ok, "original map accepts only the first battle");
        after.Map = new object();
        Assert(Master.EvaluateProgramMaster(binding, after, "battle", queue, true, true).evidenceType ==
            "PROGRAM_MASTER_BATTLE_STARTED", "bound battle after replacement");
        Assert(!Master.EvaluateProgramMaster(binding, after, "battle", queue, false, true).ok &&
            !Master.EvaluateProgramMaster(binding, after, "battle", Master.MasterQueue, true, true).ok,
            "wrong owner or first queue on replacement");
        after.Run = new object();
        Assert(!Master.EvaluateProgramMaster(binding, after, "battle", queue, true, true).ok, "different run");
        after.Run = before.Run;
        after.MapKey = before.MapKey = "MasterMap2";
        Assert(!Master.EvaluateProgramMaster(new EndgameFrameBinding(before), after, "battle", queue, true, true).ok,
            "second battle is exclusive to the third SD map");
    }

    private static TempSaveData CampBag(ItemBase material)
    {
        var run = Blank<TempSaveData>();
        run.Inventory = new List<ItemBase> { material };
        run.UseItemKeys = new List<string> { "earlier" };
        return run;
    }

    private static WorldSnapshotDto RoastReward(string key)
    {
        var latest = FrameSnapshot("reward");
        latest.endgameInputInstance = 22;
        latest.rewardDetail = new RewardStateDto { itemCount = 1 };
        latest.rewardDetail.items.Add(new WorldItemDto { key = key, stackCount = 1, identified = true });
        return latest;
    }

    private static void TestCampRoast(string material, string upgrade)
    {
        var input = new Item_Equip { itemkey = material };
        var run = CampBag(input);
        var fire = Blank<CampSave>();
        var probe = new CampItemActions.UseProbe(run, 0, fire);
        var items = new List<ItemBase> { new Item_Equip { itemkey = upgrade, _Isidentify = true,
            Enchant = input.Enchant, Curse = input.Curse } };
        var reward = RoastReward(upgrade);
        var panel = FrameSnapshot("modal_popup");
        panel.activeUiType = "UI_Camp";
        probe.BindReward(0, 22, items);
        run.UseItemKeys.Add(material);
        fire.SweetPotato = true;
        Assert(!probe.Observed(run, fire, reward, false, items), "the original equipment must be gone");
        run.Inventory[0] = null;
        Assert(probe.Observed(run, fire, reward, false, items) && probe.Observed(run, fire, panel, true, null),
            "both the exact upgrade reward and bound reopened fire settle");
        var other = Blank<CampSave>();
        other.SweetPotato = true;
        Assert(!probe.Observed(run, fire, panel, false, null) &&
            !probe.Observed(run, other, reward, false, items), "unbound panel or replaced camp");
        fire.SweetPotato = false;
        Assert(!probe.Observed(run, fire, reward, false, items) && !probe.Observed(run, fire, panel, true, null),
            "both paths require the fire flag");
        fire.SweetPotato = true;
        run.UseItemKeys[1] = upgrade;
        Assert(!probe.Observed(run, fire, reward, false, items) && !probe.Observed(run, fire, panel, true, null),
            "the use log must append exactly the input key");
        run.UseItemKeys[1] = material;
        var history = run.UseItemKeys;
        run.UseItemKeys = new List<string>(history);
        Assert(!probe.Observed(run, fire, reward, false, items), "replacement history");
        run.UseItemKeys = history;
        run.UseItemKeys.Add(material);
        Assert(!probe.Observed(run, fire, reward, false, items), "double debit");
    }

    private static void TestCampRoastRewardBinding()
    {
        foreach (var fault in new[] { "spent", "old", "other", "wrongKey", "enchant", "curse", "hidden", "extra", "swapped" })
        {
            var input = new Item_Equip { itemkey = "SweetPotato" };
            var run = CampBag(input);
            var fire = Blank<CampSave>();
            fire.SweetPotato = fault == "spent";
            var probe = new CampItemActions.UseProbe(run, 0, fire);
            var output = new Item_Equip { itemkey = fault == "wrongKey" ? "SweetPotato_1" : "SweetPotato_0",
                _Isidentify = fault != "hidden", Enchant = fault == "enchant" ? new ItemEnchant() : input.Enchant,
                Curse = fault == "curse" ? new EquipCurse() : input.Curse };
            var items = new List<ItemBase> { output };
            if (fault == "extra") items.Add(new Item_Equip());
            probe.BindReward(fault == "old" ? 22 : 0, fault == "other" ? 23 : 22, items);
            fire.SweetPotato = true;
            run.UseItemKeys.Add(input.itemkey);
            run.Inventory[0] = null;
            if (fault == "swapped") items[0] = new Item_Equip { itemkey = output.itemkey, _Isidentify = true,
                Curse = input.Curse, Enchant = input.Enchant };
            Assert(!probe.Observed(run, fire, RoastReward(output.itemkey), false, items), "reject roast " + fault);
        }
    }

    private static void TestCampOrdinaryItem()
    {
        var bread = new ItemBase { itemkey = "Bread", StackCount = 2 };
        var run = CampBag(bread);
        var probe = new CampItemActions.UseProbe(run, 0, null);
        var panel = FrameSnapshot("modal_popup");
        panel.activeUiType = "UI_Camp";
        run.UseItemKeys.Add(bread.itemkey);
        Assert(!probe.Observed(run, null, panel, true, null), "unchanged stack");
        bread.StackCount--;
        Assert(probe.Observed(run, null, panel, true, null) && !probe.Observed(run, null, panel, false, null) &&
            !probe.Observed(run, null, RoastReward("SweetPotato_0"), false, null), "ordinary items still need the fire");
    }

    private static void TestMarketOption(int nativeIndex, int cost)
    {
        var prior = PlayData.TSavedata;
        try
        {
            var run = PlayData.TSavedata = Blank<TempSaveData>();
            var ui = Blank<RandomEventUI>();
            ui.MainScript = new RE_BlackMarket();
            // Earlier buttons are absent. The only public option has index zero.
            ui.ButtonList = new List<Button> { null, null, null };
            var button = ui.ButtonList[nativeIndex] = Blank<Button>();
            for (int soul = 0; soul <= cost; soul++)
            {
                run._Soul = soul;
                var reason = FieldItemEventActions.BlockedReason(ui, button);
                var before = FrameSnapshot("event");
                before.activeEvent = new ActiveEventDto { canLeave = true };
                before.activeEvent.optionDetails.Add(WorldStateReader.MakeEventOption(0, "Market", null, true, null, reason));
                WorldStateReader.PopulateEventActions(before);
                var action = before.availableWorldActions.Find(a => a.commandType == "event_choose");
                if (soul < cost)
                {
                    Assert(!action.enabled && action.blockedReason == "INSUFFICIENT_SOULSTONES" &&
                        before.availableWorldActions.Exists(a => a.commandType == "event_close" && a.enabled),
                        "unaffordable option disabled, leaving allowed");
                    using (var h = new WorldFrameHarness("event_choose", null, before, published: action))
                    {
                        h.Tick(1, 0);
                        var receipt = h.Receipt();
                        Assert(h.HttpStatus == 409 && receipt.status == CommandStatus.Rejected &&
                            receipt.errorCode == reason && h.Captures == 1 && run._Soul == soul,
                            "rejected before native lookup on the first frame");
                    }
                    continue;
                }
                Assert(action.enabled && reason == null, "exact balance is enough");
                run._Soul--;
                Assert(FieldItemEventActions.BlockedReason(ui, button) == "INSUFFICIENT_SOULSTONES",
                    "click guard reads the current balance");
                run._Soul++;
                int calls = 0;
                var result = WorldActionExecutor.TriggerEventOption(before, 0, () => calls++, () => true, () => true);
                var after = FrameSnapshot(nativeIndex == 2 ? "enforce" : "select_skill");
                after.sequence = before.sequence + 1;
                if (nativeIndex == 2) after.eventOutcomeWindowInstanceId = 17;
                else
                {
                    after.selectSkill = new ModalSelectionDto();
                    after.selectSkill.options.Add(new ModalOptionDto());
                }
                Assert(result.customSettleEvaluator(after, false).ok && calls == 1, "normal selector opens once");
            }
            ui.MainScript = new RandomEventBaseScript();
            run._Soul = 0;
            Assert(FieldItemEventActions.BlockedReason(ui, button) == null, "other events are unaffected");
        }
        finally { PlayData.TSavedata = prior; }
    }

    private static Progress DialogueLine(DialogueUI ui, bool printing, string text)
    {
        return new Progress { nativeHandle = ui, isActive = true, nowPrinting = printing, maxText = text };
    }

    private static void TestDialogueIgnoredClicks()
    {
        foreach (var guard in new[] { "delay", "delayAfterPrint", "noSkip", "end" })
        {
            var ui = Blank<DialogueUI>();
            ui.KeyDelayB = guard == "delay" || guard == "delayAfterPrint";
            ui.NoSkip = guard == "noSkip";
            string line = guard == "end" ? "wait[end]here" : "wait";
            int clicks = 0;
            var result = WorldActionExecutor.AdvanceDialogue(FrameSnapshot("dialogue"),
                DialogueLine(ui, guard != "delayAfterPrint", line), _ => clicks++, () => DialogueLine(ui, false, line));
            Assert(!result.triggered && clicks == 0 && result.customSettleEvaluator == null && result.httpStatusCode == 409 &&
                result.errorCode == (ui.KeyDelayB ? "DIALOGUE_KEY_DELAY" : "DIALOGUE_NOT_SKIPPABLE"),
                "natural completion cannot rescue ignored click " + guard);
        }
    }

    private static void TestDialoguePrintWitness()
    {
        foreach (var effect in new[] { "none", "fastOnly", "delayOnly", "otherUi", "accepted" })
        {
            var ui = Blank<DialogueUI>();
            var after = DialogueLine(effect == "otherUi" ? Blank<DialogueUI>() : ui, true, "line");
            int clicks = 0;
            var snap = FrameSnapshot("dialogue");
            var result = WorldActionExecutor.AdvanceDialogue(snap, DialogueLine(ui, true, "line"), _ =>
            {
                clicks++;
                ui.FastText = effect != "delayOnly" && effect != "none";
                ui.KeyDelayB = effect != "fastOnly" && effect != "none";
            }, () => after);
            ui.KeyDelayB = ui.FastText = false;
            Assert(clicks == 1 && !result.customSettleEvaluator(snap, false).done, "wait for visible completion");
            after.nowPrinting = false;
            var receipt = result.customSettleEvaluator(snap, true);
            Assert(effect == "accepted" ? receipt.ok && receipt.evidenceType == "DIALOGUE_PROGRESSED" :
                receipt.status == CommandStatus.OutcomeUnknown, "printing evidence " + effect);
        }
    }

    private static void TestDialogueCompletedLine()
    {
        var ui = Blank<DialogueUI>();
        ui.NoSkip = true;
        var snap = FrameSnapshot("dialogue");
        var after = DialogueLine(ui, false, "finished[end]");
        var result = WorldActionExecutor.AdvanceDialogue(snap, DialogueLine(ui, false, after.maxText),
            _ => after.maxText = "next", () => after);
        Assert(result.triggered && result.customSettleEvaluator(snap, false).ok,
            "NoSkip and [end] do not block CallOption after printing");
    }
}
