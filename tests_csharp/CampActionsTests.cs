using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Reflection;
using System.Runtime.Serialization;
using ChronoArkGameBridge;
using GameDataEditor;

public static partial class CommandExecutorDynamicTests
{
    private static void Test_EnforcementUsesSavedSkillIdentity()
    {
        // The two keys were observed for the same card in the live camp; the native clone copies the Seed.
        var saved = SavedSkill(501, "S_SilverStein_1");
        var lookalike = SavedSkill(502, "S_SilverStein_1");
        var displayed = SavedSkill(501, "456948d3-7633-4bcd-a769-db6591212529");
        var deck = new List<CharInfoSkillData> { lookalike, saved };
        int index;
        Assert(ReferenceEquals(CampEnforceActions.ResolveSavedTarget(deck, displayed, out index), saved) && index == 1,
            "runtime clone maps to the exact saved skill, even with a different GDE key");
        Assert(CampEnforceActions.ResolveSavedTarget(new List<CharInfoSkillData> { lookalike }, displayed, out index) == null,
            "the same skill definition with a different native identity cannot substitute");
        Assert(CampEnforceActions.ResolveSavedTarget(new List<CharInfoSkillData> { saved, saved }, displayed, out index) == null,
            "an ambiguous native identity must fail closed");
        saved.SKillExtended = (Skill_Extended)FormatterServices.GetUninitializedObject(typeof(SkillEn_TauntTargetDamage));
        Assert(CampEnforceActions.ResolveSavedTarget(deck, displayed, out index) == null,
            "an already enhanced skill must not be accepted again");
    }

    private static CharInfoSkillData SavedSkill(int seed, string key)
    {
        var entry = (CharInfoSkillData)FormatterServices.GetUninitializedObject(typeof(CharInfoSkillData));
        var definition = (GDESkillData)FormatterServices.GetUninitializedObject(typeof(GDESkillData));
        typeof(CharInfoSkillData).GetField("_Seed", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(entry, seed);
        typeof(GDESkillData).GetField("_key", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(definition, key);
        entry.SkillInfo = definition;
        return entry;
    }

    private static void Test_CampStageUsesNativeFieldKeys()
    {
        Assert(CampActions.IsCampStage(GDEItemKeys.Stage_Stage_Camp), "the first camp enables field actions");
        Assert(CampActions.IsCampStage(GDEItemKeys.Stage_Stage2_Camp), "the verified later camp enables field actions");
        Assert(CampActions.IsCampStage(GDEItemKeys.Stage_Stage3_Camp), "the third camp enables field actions");
        Assert(CampActions.IsCampStage(GDEItemKeys.Stage_Stage4_Camp), "the fourth camp enables field actions");
        Assert(!CampActions.IsCampStage(GDEItemKeys.Stage_Stage2_2) && !CampActions.IsCampStage(null),
            "combat fields and uninitialized stages retain their original movement rules");
        foreach (string stage in new[] { "Stage2_1", "Stage2_2", "Stage3" })
        {
            var field = new WorldSnapshotDto
            {
                sceneMode = "overworld", overworld = new OverworldMapDto { stageKey = stage, isCamp = true }
            };
            Assert(!CampActions.IsCampField(field), "the native post-boss camp flag does not make a combat field a camp");
        }

        // Register independently in this existing suite entry point.
        WorldObserverPurityTests.RunAll(Run);
        Run("WorldCommerceAudit_W01_ProtectedNotOfferedOrDiscarded", AuditProtectedDiscards);
        Run("WorldCommerceAudit_W01_OneUnitAndLastUnit", AuditDiscardUnits);
        Run("WorldCommerceAudit_W01_WrongStackOrQuantityIsUnknown", AuditDiscardMismatch);
        Run("WorldCommerceAudit_W03_SingleSpecialNeedsEffectAndSource", AuditSingleReward);
        Run("WorldCommerceAudit_W03_RecordsRequireExactUnlockAndOwner", AuditRecordRewards);
        Run("WorldCommerceAudit_W03_AnvilAndRelicExpansion", AuditSpecialBatch);
        Run("WorldCommerceAudit_W03_PartialAndExactOrdinaryDelivery", AuditMixedRewards);
        Run("WorldCommerceAudit_W04_CharacterSheetOwnsForeground", AuditStoreForeground);
        Run("WorldCommerceAudit_W06_OneUnitCapacityAndExceptions", AuditStoreCapacity);
        Run("WorldCommerceAudit_W06_PreflightRejectsWithoutCheckout", AuditCheckout);
        Run("WorldCommerceAudit_W10_FullBagAndMixedRewards", AuditRewardCapacity);
        Run("WorldCommerceAudit_W10_WholeStackVersusPartialMerge", AuditRewardMerge);
    }

    private static T CommerceObject<T>() where T : UnityEngine.Object
    {
        var value = Blank<T>();
        typeof(UnityEngine.Object).GetField("m_CachedPtr", BindingFlags.NonPublic | BindingFlags.Instance)
            .SetValue(value, new IntPtr(1));
        return value;
    }

    private static ItemBase CommerceItem(string key, int count = 1, int max = 1, bool equip = false, bool outside = false)
    {
        var item = Blank<ItemBase>();
        item.itemkey = key;
        item.StackCount = count;
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        typeof(ItemBase).GetField("maxstack", flags).SetValue(item, max);
        typeof(ItemBase).GetField("equip", flags).SetValue(item, equip);
        typeof(ItemBase).GetField("outInventory", flags).SetValue(item, outside);
        return item;
    }

    private static Item_Active CommerceActive(bool special)
    {
        var item = Blank<Item_Active>();
        item.itemkey = special ? "special" : "active";
        item.StackCount = 1;
        item.Data = Blank<GDEItem_ActiveData>();
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        typeof(IGDEData).GetField("_key", flags).SetValue(item.Data, item.itemkey);
        typeof(GDEItem_ActiveData).GetField("_Special", flags).SetValue(item.Data, special);
        return item;
    }

    private static void CommerceRows(List<ItemBase> slots, List<WorldItemDto> rows)
    {
        for (int i = 0; i < slots.Count; i++)
            if (slots[i] != null)
                rows.Add(new WorldItemDto { index = i, key = slots[i].itemkey, identified = true, stackCount = slots[i].StackCount });
    }

    private static WorldSnapshotDto CommercePanel(List<ItemBase> slots, params ItemBase[] items)
    {
        var rewards = new List<ItemBase>(items);
        var snap = FrameSnapshot("reward");
        snap.inventoryFreeSlots = slots.Count(item => item == null);
        snap.rewardDetail = new RewardStateDto();
        CommerceRows(slots, snap.inventory);
        CommerceRows(rewards, snap.rewardDetail.items);
        snap.rewardDetail.itemCount = snap.rewardDetail.items.Count;
        WorldStateReader.PopulateRewardActions(snap, slots, rewards);
        return snap;
    }

    // Use the real InventoryManager.DelItem(ItemBase, int) loop, substituting
    // only the virtual mutations that normally refresh Unity components.
    private sealed class CommerceBag : InventoryManager
    {
        internal int Deletes, Decrements, Adds;
        internal Action<int> OnDecrement;
        internal Action OnAdd;
        internal bool KeepSource;

        public override void DelItem(int index)
        {
            Deletes++;
            if (!KeepSource) InventoryItems[index] = null;
        }

        public override void DelItemStack(int index)
        {
            Decrements++;
            if (OnDecrement != null) OnDecrement(index);
            else if (--InventoryItems[index].StackCount == 0) DelItem(index);
        }

        public override bool AddNewItem(ItemBase item)
        {
            Adds++;
            if (OnAdd != null) OnAdd();
            return true;
        }
    }

    private static CommerceBag CommerceInventory(params ItemBase[] items)
    {
        var bag = CommerceObject<CommerceBag>();
        typeof(InventoryManager).GetField("_items", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(bag, new List<ItemBase>(items));
        return bag;
    }

    private static CommandResultDto AuditDiscard(CommerceBag bag, int index, int expectedHttp)
    {
        var prior = PartyInventory.InvenM;
        try
        {
            PartyInventory.InvenM = bag;
            var panel = CommercePanel(bag.InventoryItems, CommerceItem("reward"));
            var direct = WorldStateReader.MakeAction("discard_inventory_item", "", "",
                new Dictionary<string, object> { { "itemIndex", index } });
            using (var h = new WorldFrameHarness(direct.commandType, null, panel, published: direct, settleBudgetMs: 80))
            {
                h.Tick(1, 0);
                h.Tick(2, 10);
                h.Tick(3, 100);
                var result = h.Receipt();
                Assert(h.HttpStatus == expectedHttp, "discard HTTP " + h.HttpStatus + " / " + result.errorCode);
                return result;
            }
        }
        finally { PartyInventory.InvenM = prior; }
    }

    private static void AuditProtectedDiscards()
    {
        var locked = Blank<Item_Passive>();
        locked.itemkey = "locked";
        locked.StackCount = 1;
        locked.Unchangeable = true;
        locked.MyManager = CommerceObject<ArkPartsInven>();
        Assert(locked.UnChangeable, "native instance lock active");
        var missing = CommerceActive(false);
        missing.Data = null;
        var bag = CommerceInventory(CommerceItem(GDEItemKeys.Item_Active_LucysNecklace),
            CommerceItem(GDEItemKeys.Item_Active_LucysNecklace2), CommerceItem(GDEItemKeys.Item_Active_LucysNecklace3),
            CommerceItem(GDEItemKeys.Item_Active_LucysNecklace4), CommerceActive(true), locked, missing, CommerceActive(false));
        var slots = bag.InventoryItems;
        var offered = CommercePanel(slots, CommerceItem("reward")).availableWorldActions
            .FindAll(action => action.commandType == "discard_inventory_item");
        Assert(offered.Count == 1 && (int)offered[0].payload["itemIndex"] == 7, "only the ordinary active item can be discarded");
        for (int index = 0; index < 7; index++)
        {
            var original = slots[index];
            var result = AuditDiscard(bag, index, 409);
            Assert(result.status == CommandStatus.Rejected && result.errorCode == "INVENTORY_ITEM_PROTECTED" &&
                bag.Deletes == 0 && bag.Decrements == 0 && ReferenceEquals(original, slots[index]) && original.StackCount == 1,
                "protected slot " + index + " must reject before native mutation");
        }
    }

    private static void AuditDiscardUnits()
    {
        var stack = CommerceItem("stack", 2, 5);
        var bag = CommerceInventory(CommerceItem("stack", 3, 5), stack);
        var first = AuditDiscard(bag, 1, 200);
        Assert(first.ok && first.verification.provenFacts.Contains("discarded:stackx1") &&
            !first.verification.provenFacts.Contains("inventory_slot_emptied:1") &&
            bag.Decrements == 1 && bag.Deletes == 0 && ReferenceEquals(stack, bag.InventoryItems[1]) &&
            stack.StackCount == 1 && bag.InventoryItems[0].StackCount == 3, "exactly one from the selected stack");
        var last = AuditDiscard(bag, 1, 200);
        Assert(last.ok && last.verification.provenFacts.Contains("inventory_slot_emptied:1") &&
            bag.Decrements == 2 && bag.Deletes == 1 && bag.InventoryItems[1] == null, "last unit frees the slot");
    }

    private static void AuditDiscardMismatch()
    {
        foreach (var variant in new[] { "whole", "other", "double" })
        {
            var bag = CommerceInventory(CommerceItem("a", 2, 3), CommerceItem("a", 2, 3));
            bag.OnDecrement = i =>
            {
                if (variant == "whole") bag.InventoryItems[i] = null;
                else
                {
                    bag.InventoryItems[0].StackCount--;
                    if (variant == "double") bag.InventoryItems[i].StackCount--;
                }
            };
            var result = AuditDiscard(bag, 1, 500);
            Assert(result.status == CommandStatus.OutcomeUnknown && result.errorCode == "INVENTORY_DISCARD_UNVERIFIED" &&
                bag.Decrements == 1, "never certify an incorrect discard: " + variant);
        }
    }

    private static void AuditSingleReward()
    {
        var priorBag = PartyInventory.InvenM;
        var priorRun = PlayData.TSavedata;
        try
        {
            foreach (var variant in new[] { "delivered", "no_effect", "no_removal", "run_changed", "late" })
            {
                var source = CommerceInventory(CommerceItem(GDEItemKeys.Item_Misc_BlackironMoru));
                var run = PlayData.TSavedata = Blank<TempSaveData>();
                var bag = CommerceInventory(CommerceItem("full"));
                PartyInventory.InvenM = bag;
                source.KeepSource = variant == "no_removal";
                bag.OnAdd = () => run.CampAnvilPlus = variant != "no_effect" && variant != "late";
                var snap = CommercePanel(bag.InventoryItems, source.InventoryItems[0]);
                var trigger = WorldActionExecutor.ClaimSpecialReward(snap, source, 0, source.InventoryItems[0]);
                if (variant == "run_changed") PlayData.TSavedata = Blank<TempSaveData>();
                if (variant == "late") run.CampAnvilPlus = true;
                var outcome = trigger.customSettleEvaluator(snap, true);
                Assert(bag.Adds == 1 && source.Deletes == 1 && bag.InventoryItems[0].itemkey == "full" &&
                    (variant == "delivered" ? outcome.ok && outcome.evidenceType == "REWARD_ITEM_CLAIMED" :
                        !outcome.ok && outcome.errorCode == "REWARD_ITEM_CLAIM_UNVERIFIED"), "single reward " + variant);
            }
        }
        finally { PartyInventory.InvenM = priorBag; PlayData.TSavedata = priorRun; }
    }

    private sealed class CommerceRewards : WorldActionExecutor.INativeRoutePrimitives
    {
        internal readonly TempSaveData Run = Blank<TempSaveData>();
        internal NewSaveData Save = Blank<NewSaveData>();
        internal readonly List<ItemBase> Rewards;
        internal List<ItemBase> Bag = new List<ItemBase> { CommerceItem("occupied") };
        internal int Calls;
        internal Action Transfer;
        internal bool Closed;

        internal CommerceRewards(params ItemBase[] rewards)
        {
            Rewards = new List<ItemBase>(rewards);
            Run.Passive_Itembase = new List<ItemBase> { null };
            Run.ArkPassivePlus = 2;
            Save.unlockList.UnlockRecord = new List<string>();
        }

        public WorldActionExecutor.RewardClaimSnapshot ReadRewardClaimState(List<object> tracked)
        {
            var snap = new WorldActionExecutor.RewardClaimSnapshot
            {
                rewardPanel = Closed ? null : this, rewardActive = !Closed, run = Run, timeMoneySave = Save
            };
            snap.ReadPartyBag(Bag, tracked);
            if (!Closed) snap.ReadRewardItems(Rewards);
            return snap;
        }

        public void InvokeRewardClaimAllRaw() { Calls++; Transfer(); }

        internal CommandResultDto Claim(int expectedHttp)
        {
            using (var h = new WorldFrameHarness("reward_claim_all", null, route: this, settleBudgetMs: 80,
                capture: () => Closed ? FrameSnapshot("overworld") : CommercePanel(Bag, Rewards.ToArray())))
            {
                h.Tick(1, 0);
                h.Tick(2, 10);
                h.Tick(3, 100);
                var result = h.Receipt();
                Assert(h.HttpStatus == expectedHttp && result.ok == (expectedHttp == 200) &&
                    Calls == (expectedHttp == 409 ? 0 : 1), RewardReceiptDetails("special reward", h.HttpStatus, result));
                return result;
            }
        }

        public WorldActionExecutor.DialogueProgressSnapshot ReadDialogueState() { throw new NotSupportedException(); }
        public void InvokeDialogueNextRaw(WorldActionExecutor.DialogueProgressSnapshot target) { throw new NotSupportedException(); }
        public WorldActionExecutor.ArkStartSnapshot ReadArkStartState() { throw new NotSupportedException(); }
        public void InvokeArkStartRaw(WorldActionExecutor.ArkStartRoute route, WorldActionExecutor.ArkStartSnapshot before) { throw new NotSupportedException(); }
        public WorldActionExecutor.PreRunCharSelectSnapshot ReadPreRunCharSelectState() { throw new NotSupportedException(); }
        public void InvokePreRunToggleCharRaw(WorldActionExecutor.PreRunCharEntry target) { throw new NotSupportedException(); }
    }

    private static void AuditRecordRewards()
    {
        string[] items = { GDEItemKeys.Item_Misc_Record_1, GDEItemKeys.Item_Misc_Record_2, GDEItemKeys.Item_Misc_Record_3,
            GDEItemKeys.Item_Misc_Record_4, GDEItemKeys.Item_Misc_Record_5, GDEItemKeys.Item_Misc_Record_6,
            GDEItemKeys.Item_Misc_Record_7, GDEItemKeys.Item_Misc_Record_8, GDEItemKeys.Item_Misc_Record_9 };
        string[] unlocks = { "ProjectProgress", "Project2", "WarmDay", "With66as7JWI", "OldPicture",
            "LucyDiary", "Betrayal", "OldDiary", "News" };
        for (int i = 0; i < items.Length; i++)
            Assert(WorldActionExecutor.RewardRecordKey(items[i]) == unlocks[i], "native RecordUnlock mapping " + i);
        foreach (var variant in new[] { "new", "known", "wrong", "retained", "switched", "unreadable" })
        {
            var route = new CommerceRewards(items.Select(key => CommerceItem(key)).ToArray());
            if (variant == "known") route.Save.unlockList.UnlockRecord.AddRange(unlocks);
            if (variant == "unreadable") route.Save = null;
            route.Transfer = () =>
            {
                if (variant == "switched") route.Save = Blank<NewSaveData>();
                if (variant != "known") route.Save.unlockList.UnlockRecord = new List<string>(unlocks);
                if (variant == "wrong") route.Save.unlockList.UnlockRecord[3] = "another";
                for (int i = 0; i < items.Length; i++)
                    if (i != 0 || variant != "retained") route.Rewards[i] = null;
                route.Closed = true;
            };
            route.Claim(variant == "unreadable" ? 409 : variant == "known" || variant == "new" ? 200 : 500);
        }
    }

    private static void AuditSpecialBatch()
    {
        foreach (var variant in new[] { "ok", "anvil", "plus", "slots", "key", "over", "source" })
        {
            var route = new CommerceRewards(CommerceItem(GDEItemKeys.Item_Misc_BlackironMoru),
                CommerceItem(GDEItemKeys.Item_Misc_ArtifactPlusInven), CommerceItem(GDEItemKeys.Item_Misc_VoiceRecording_0));
            route.Transfer = () =>
            {
                route.Run.CampAnvilPlus = variant != "anvil";
                route.Run.ArkKeyOn = variant != "key";
                route.Run.ArkPassivePlus += variant == "over" ? 4 : variant == "plus" ? 1 : 2;
                route.Run.Passive_Itembase.Add(null);
                if (variant != "slots") route.Run.Passive_Itembase.Add(null);
                route.Rewards[0] = route.Rewards[1] = null;
                if (variant != "source") route.Rewards[2] = null;
                route.Closed = true;
            };
            var result = route.Claim(variant == "ok" ? 200 : 500);
            Assert(variant == "ok" ? result.verification.evidenceType == "REWARD_CLAIM_VERIFIED" :
                result.status == CommandStatus.OutcomeUnknown, "special batch " + variant);
        }
    }

    private static void AuditMixedRewards()
    {
        foreach (var variant in new[] { "full", "missing_effect", "ok", "short", "excess", "wrong", "swapped", "other_delta", "detached" })
        {
            var route = new CommerceRewards(CommerceItem(GDEItemKeys.Item_Misc_BlackironMoru), CommerceItem("ordinary", 2, 5));
            bool partial = variant == "full" || variant == "missing_effect";
            if (!partial) route.Bag[0] = CommerceItem("ordinary", 1, 5);
            if (variant == "other_delta") route.Bag.Add(CommerceItem("old"));
            route.Transfer = () =>
            {
                route.Rewards[0] = null;
                route.Run.CampAnvilPlus = variant != "missing_effect";
                if (partial) return;
                route.Rewards[1] = null;
                route.Closed = true;
                if (variant == "swapped") route.Bag = new List<ItemBase>(route.Bag);
                if (variant == "other_delta") route.Bag[1] = CommerceItem("new");
                if (variant == "detached")
                {
                    route.Run.ActiveInventory = new List<ItemBase> { CommerceItem("ordinary", 2) };
                    return;
                }
                route.Bag[0] = CommerceItem(variant == "wrong" ? "foreign" : "ordinary",
                    variant == "short" ? 2 : variant == "excess" ? 4 : 3, 5);
            };
            var result = route.Claim(variant == "ok" || variant == "full" ? 200 : 500);
            if (variant == "full")
                Assert(result.verification.evidenceType == "REWARD_PARTIAL_INVENTORY_FULL" &&
                    result.verification.provenFacts.Contains("special_rewards_delivered:1"), "only a verified special was delivered");
        }
    }

    private static CommandResultDto CommerceBuy(WorldActionExecutor.INativeStorePrimitives store,
        Func<WorldSnapshotDto> capture, int expectedHttp)
    {
        var dispatcher = new MainThreadDispatcher();
        using (var stop = new ManualResetEventSlim(false))
        {
            var worker = new Thread(() => { while (!stop.IsSet) { dispatcher.Drain(); Thread.Sleep(2); } });
            worker.Start();
            try
            {
                var exec = new WorldActionExecutor(dispatcher, capture, null, storePrimitives: store,
                    settlePollMs: 15, settleMaxWaitMs: 120);
                int http;
                var result = RunWorldCmd(exec, "store_buy_item", new CommandPayload { optionIndex = 0 }, out http);
                Assert(http == expectedHttp, "checkout HTTP " + http + " / " + result.errorCode);
                return result;
            }
            finally { stop.Set(); worker.Join(); }
        }
    }

    private static void AuditStoreForeground()
    {
        var prior = UIManager.NowActiveUI;
        try
        {
            var sheet = CommerceObject<CharStatV4>();
            UIManager.NowActiveUI = sheet;
            var shop = CommerceObject<BuyWindow>();
            Assert(ReferenceEquals(sheet, WorldStateReader.ForegroundWindow<CharStatV4>(sheet, ui => true)) &&
                ReferenceEquals(shop, WorldStateReader.ForegroundWindow<BuyWindow>(shop, ui => true)) &&
                WorldStateReader.ForegroundWindow<BuyWindow>(shop, ui => false) == null, "only the live foreground owner");
            Assert(WorldStateReader.ForegroundWindow<BuyWindow>(sheet) == null &&
                WorldStateReader.ForegroundWindow<StoreUIMain>(sheet) == null, "neither shelf nor store menu owns input");
            // Character rendering needs Unity. Check the compiled window bindings
            // and exercise the actual native store guard with the sheet in front.
            using (var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(typeof(WorldStateReader).Assembly.Location))
            {
                var windows = assembly.MainModule.GetType(typeof(WorldStateReader).FullName).NestedTypes.Single(t => t.Name == "WorldWindows");
                var reads = windows.Methods.Single(m => m.Name == "Read").Body.Instructions
                    .Select(i => i.Operand).OfType<Mono.Cecil.GenericInstanceMethod>().ToList();
                foreach (var type in new[] { "BuyWindow", "StoreUIMain", "CharStatV4" })
                    Assert(reads.Any(m => m.Name == "ForegroundWindow" && m.GenericArguments[0].Name == type),
                        "sample foreground " + type);
                Assert(!reads.Any(m => m.Name == "FindActive" && (m.GenericArguments[0].Name == "BuyWindow" ||
                    m.GenericArguments[0].Name == "StoreUIMain")), "no background shop fallback");
            }
            var snap = FrameSnapshot("char_stat");
            snap.activeUiType = "CharStatV4";
            var result = CommerceBuy(null, () => snap, 409);
            Assert(result.errorCode == "BUY_WINDOW_NOT_ACTIVE" && result.status == CommandStatus.Rejected,
                "the native owner check rejects a background store");
            var stale = CommerceBuy(null, () => FrameSnapshot("store"), 409);
            Assert(stale.errorCode == "BUY_WINDOW_NOT_ACTIVE", "a stale store snapshot cannot bypass live foreground ownership");
        }
        finally { UIManager.NowActiveUI = prior; }
    }

    private sealed class CommerceStore : WorldActionExecutor.INativeStorePrimitives
    {
        internal readonly FakeStorePrimitives Shop = new FakeStorePrimitives();
        internal readonly List<ItemBase> Bag = new List<ItemBase> { CommerceItem("a", 4, 4) };
        internal readonly ItemBase Shelf;

        internal CommerceStore(bool equipment = false)
        {
            Shelf = equipment ? CommerceItem("equipment", equip: true) : CommerceItem("a", 5, 6);
            Shop.SellItems.Add(new FakeStorePrimitives.FakeStoreItem { Key = Shelf.itemkey, UnitPrice = 100, StackCount = Shelf.StackCount });
        }

        public bool IsStoreBuyActive() { return Shop.IsStoreBuyActive(); }
        public int GetActiveStoreItemCount() { return Shop.GetActiveStoreItemCount(); }
        public bool TryReadStoreItem(int index, out WorldActionExecutor.StoreItemSnapshot item, out string error)
        {
            if (!Shop.TryReadStoreItem(index, out item, out error)) return false;
            item.inventoryFull = WorldActionExecutor.StoreInventoryFull(Bag, Shelf);
            return true;
        }
        public bool TryReadGold(out int gold, out string error) { return Shop.TryReadGold(out gold, out error); }
        public bool TryReadDeliverySnapshot(WorldActionExecutor.StoreItemSnapshot target,
            out WorldActionExecutor.StoreDeliverySnapshot state, out string error)
        {
            return Shop.TryReadDeliverySnapshot(target, out state, out error);
        }
        public void InvokeNativeStoreBuyRaw(WorldActionExecutor.StoreItemSnapshot target) { Shop.InvokeNativeStoreBuyRaw(target); }
    }

    private static void AuditStoreCapacity()
    {
        var slots = new List<ItemBase> { CommerceItem("stack", 2, 3) };
        var equipment = CommerceItem("equip", equip: true);
        Assert(WorldActionExecutor.StoreInventoryFull(slots, equipment) &&
            WorldActionExecutor.StoreInventoryFull(slots, CommerceItem("both", equip: true, outside: true)),
            "equipment still needs capacity");
        Assert(!WorldActionExecutor.StoreInventoryFull(slots, CommerceItem("stack", 8, 9)) &&
            !WorldActionExecutor.StoreInventoryFull(slots, CommerceItem("ticket", outside: true)), "one unit or outside inventory");
        Assert(slots[0].StackCount == 2 && equipment.StackCount == 1, "read-only capacity check");
        slots.Add(null);
        Assert(!WorldActionExecutor.StoreInventoryFull(slots, equipment) &&
            WorldActionExecutor.StoreInventoryFull(slots, CommerceItem(GDEItemKeys.Item_Active_LucysNecklace)),
            "scratch inventory has a free slot but rejects the first necklace");
    }

    private static void AuditCheckout()
    {
        var equipment = new CommerceStore(true);
        var full = CommerceBuy(equipment, equipment.Shop.CaptureSnapshot, 409);
        Assert(full.errorCode == "INVENTORY_FULL" && equipment.Shop.NativeBuyCalls == 0 &&
            equipment.Shop.Gold == 500 && equipment.Shop.SellItems.Single().StackCount == 1,
            "an affordable equipment purchase needs a new slot");

        var store = new CommerceStore();
        var quote = new WorldItemDto { price = 100, index = 0 };
        var offer = WorldStateReader.StoreBuyAction(quote, 500, false,
            WorldActionExecutor.StoreInventoryFull(store.Bag, store.Shelf));
        Assert(!offer.enabled && offer.blockedReason == "INVENTORY_FULL", "disabled shelf offer");
        var rejected = CommerceBuy(store, store.Shop.CaptureSnapshot, 409);
        Assert(rejected.errorCode == "INVENTORY_FULL" && rejected.status == CommandStatus.Rejected &&
            store.Shop.NativeBuyCalls == 0 && store.Shop.Gold == 500 && store.Shop.SellItems[0].StackCount == 5,
            "no staging, charge or stock loss");
        store.Bag[0].StackCount--;
        offer = WorldStateReader.StoreBuyAction(quote, 500, false, WorldActionExecutor.StoreInventoryFull(store.Bag, store.Shelf));
        Assert(offer.enabled && offer.blockedReason == null, "single free stack unit enables purchase");
        Assert(CommerceBuy(store, store.Shop.CaptureSnapshot, 200).ok && store.Shop.NativeBuyCalls == 1 &&
            store.Shop.Gold == 400 && store.Shop.SellItems[0].StackCount == 4, "buy exactly one unit");
    }

    private static void CheckClaimOffer(WorldSnapshotDto snap, int? index, bool enabled)
    {
        var action = snap.availableWorldActions.Single(a => index.HasValue ?
            a.commandType == "reward_claim_item" && (int)a.payload["itemIndex"] == index.Value :
            a.commandType == "reward_claim_all");
        Assert(action.enabled == enabled && action.blockedReason == (enabled ? null : "INVENTORY_FULL"),
            "claim " + (index.HasValue ? index.ToString() : "all") + " enabled=" + enabled);
    }

    private static void AuditRewardCapacity()
    {
        var bag = new List<ItemBase> { CommerceItem("stack", 1, 2) };
        var equip = CommerceItem("equipment", equip: true);
        var only = CommercePanel(bag, null, equip);
        CheckClaimOffer(only, null, false);
        CheckClaimOffer(only, 1, false);
        var mixed = CommercePanel(bag, equip, null, CommerceItem("stack"), CommerceItem(GDEItemKeys.Item_Misc_Gold),
            CommerceItem(GDEItemKeys.Item_Misc_Soul), CommerceItem(GDEItemKeys.Item_Misc_TimeMoney),
            CommerceItem(GDEItemKeys.Item_Misc_ArtifactPlusInven), CommerceItem(GDEItemKeys.Item_Misc_BlackironMoru),
            CommerceItem(GDEItemKeys.Item_Misc_Record_9), CommerceItem(GDEItemKeys.Item_Misc_VoiceRecording_0),
            CommerceItem("Record_999"));
        CheckClaimOffer(mixed, null, true);
        CheckClaimOffer(mixed, 0, false);
        for (int i = 2; i <= 9; i++) CheckClaimOffer(mixed, i, true);
        CheckClaimOffer(mixed, 10, false);
        bag.Add(null);
        var free = CommercePanel(bag, equip);
        CheckClaimOffer(free, null, true);
        CheckClaimOffer(free, 0, true);
        Assert(!free.availableWorldActions.Exists(a => a.commandType == "discard_inventory_item"), "no discard prompt with space");
    }

    private static void AuditRewardMerge()
    {
        var bag = new List<ItemBase> { CommerceItem("stack", 2, 3) };
        var stack = CommerceItem("stack", 2, 3);
        var partial = CommercePanel(bag, stack);
        CheckClaimOffer(partial, null, true);
        CheckClaimOffer(partial, 0, false);
        bag.Add(CommerceItem("stack", 2, 3));
        CheckClaimOffer(CommercePanel(bag, stack), 0, true);
        Assert(stack.StackCount == 2 && bag.All(item => item.StackCount == 2), "no mutation while publishing");
    }

    private static void Test_CampItemTargetBinding()
    {
        var view = new CampItemsDto { modalSessionId = "fire" };
        view.targets.Add(new CampItemTargetDto { itemIndex = 1, stackCount = 2, modalOptionId = "bread" });
        var p = new CommandPayload { modalSessionId = "fire", modalOptionId = "bread", itemIndex = 1 };
        Assert(CampItemActions.Offered(view, p), "current inventory slot");
        p.itemIndex = 0;
        Assert(!CampItemActions.Offered(view, p), "moved item");
        p.itemIndex = 1;
        p.modalOptionId = "other";
        Assert(!CampItemActions.Offered(view, p), "different item");
        p.modalOptionId = "bread";
        view.modalSessionId = "reopened";
        Assert(!CampItemActions.Offered(view, p), "reopened panel");
    }

    private static void Test_CrimsonFieldWithoutMapTerrain()
    {
        var map = new OverworldMapDto { stageKey = "Stage_Crimson", mapReady = true };
        Assert(WorldStateReader.IsCrimsonWalkField(map), "village spawn has no minimap terrain");
        map.fullMapOpen = true;
        Assert(!WorldStateReader.IsCrimsonWalkField(map), "map overlay");
        map.fullMapOpen = false;
        map.movementLocked = true;
        Assert(!WorldStateReader.IsCrimsonWalkField(map), "controller lock");
        map.movementLocked = false;
        map.mapReady = false;
        Assert(!WorldStateReader.IsCrimsonWalkField(map), "scene transition");
        map.mapReady = true;
        map.stageKey = "Stage2_1";
        Assert(!WorldStateReader.IsCrimsonWalkField(map), "unrelated empty map");
    }

    private static void Test_HatchRoadNeedsVisibleGround()
    {
        var ground = WorldStateReader.ProjectMapMarker(6, 8, true, false, "ground");
        Assert(WorldStateReader.HasGroundPath(false, ground), "public ground preserves the route");
        Assert(!WorldStateReader.HasGroundPath(true, ground) &&
            !WorldStateReader.HasGroundPath(false, WorldStateReader.ProjectMapMarker(6, 8, false, false, "ground")) &&
            !WorldStateReader.HasGroundPath(false, WorldStateReader.ProjectMapMarker(6, 8, true, false, "event")),
            "preview, fog and other icons cannot reveal a route");
    }

    private static void Test_CampEntryReadsOnlyVisibleSceneryPaths()
    {
        Assert(WorldStateReader.IsVisibleCampTile(true, false, "DemoEvent_Start", true),
            "the rendered spawn path can precede map reveal at (1,3)");
        Assert(WorldStateReader.IsVisibleCampTile(true, false, "Road", true),
            "the visible corridor can precede the minimap");
        Assert(!WorldStateReader.IsVisibleCampTile(false, true, "Road", true),
            "previous reveal does not expose off-camera camp tiles");
        Assert(!WorldStateReader.IsVisibleCampTile(true, false, "HiddenWall", true) &&
            !WorldStateReader.IsVisibleCampTile(true, false, "Event", true) &&
            !WorldStateReader.IsVisibleCampTile(true, false, "Road", false),
            "the scenery exception cannot expose hidden events or blocked geometry");
    }

    private static void Test_CampApproachRequiresReachableTileAndNativeSelection()
    {
        var current = new VisibleTileDto { x = 3, y = 4, walkable = true, distance = 0 };
        Assert(CampActions.MakeFacilityApproach(current, "Campfire / Camp Menu") == null,
            "visible but unreachable facilities do not advertise a walk");
        current.reachable = true;
        var fire = CampActions.MakeFacilityApproach(current, "Campfire / Camp Menu");
        Assert(fire.commandType == "overworld_move_tile" && fire.label == "Walk to (3,4) toward Campfire / Camp Menu" &&
            (string)fire.payload["optionLabel"] == "Campfire / Camp Menu",
            "an approach can start on the anchor tile and keeps the distinct facility target");
        Assert(CampActions.MakeFacilityApproach(current, CampActions.MainStoryPortal).commandType ==
            EndgameTrueEndingActions.PortalEnter, "the touch portal retains the ending confirmation command");

        var latest = new WorldSnapshotDto
        {
            sceneMode = "overworld", stateHash = "1234567890abcdef", overworld = new OverworldMapDto
            {
                stageKey = "Stage_Camp", playerX = 3, playerY = 4
            }
        };
        Assert(WorldActionExecutor.EvaluateCampApproach(latest, false, true, false, 2, "").done == false,
            "reaching the tile does not prove native interaction range");
        Assert(WorldActionExecutor.EvaluateCampApproach(latest, true, true, false, 2, "").errorCode ==
            "CAMP_FACILITY_NOT_REACHED", "a grounded stop without native selection is a short walk");
        Assert(WorldActionExecutor.EvaluateCampApproach(latest, false, true, true, 2, "").status ==
            CommandStatus.Succeeded, "the exact native selection verifies an approach");
    }

    private static void Test_CampLeaveCanSettleUnderRecruitPassive()
    {
        var latest = new WorldSnapshotDto
        {
            overworld = new OverworldMapDto { stageKey = "Stage2_Camp" },
            sceneMode = "modal_popup",
            activeUiType = typeof(PassiveUnlock).Name
        };
        Assert(CampActions.IsCampLeaveScene(latest, "Stage2_Camp", true),
            "a recruitment passive may cover the restored field");
        Assert(!CampActions.IsCampLeaveScene(latest, "Stage2_Camp", false),
            "a passive popup cannot stand in for ordinary departure");
        Assert(!CampActions.IsCampLeaveScene(latest, "Stage_Camp", true),
            "a different field cannot settle the original camp");
        latest.activeUiType = typeof(UI_EnforceComplete).Name;
        Assert(!CampActions.IsCampLeaveScene(latest, "Stage2_Camp", true),
            "an unrelated popup cannot settle the recruitment path");
        latest.sceneMode = "overworld";
        Assert(CampActions.IsCampLeaveScene(latest, "Stage2_Camp", false),
            "returning to the original field still settles ordinary departure");
    }

    private static void Test_CampRecruitCandidate()
    {
        var shown = new CampRecruitDto();
        shown.characters.Add(new CampRecruitCharacterDto { key = "Sizz", index = 0 });
        shown.characters.Add(new CampRecruitCharacterDto { key = "Azar", index = 2 });

        Assert(CampActions.ResolveCandidate(shown, new CommandPayload { characterKey = "Sizz" }).index == 0,
            "key-only payload resolves a displayed card");
        Assert(CampActions.ResolveCandidate(shown, new CommandPayload { optionIndex = 2 }).key == "Azar",
            "index-only payload resolves a displayed card");
        Assert(CampActions.ResolveCandidate(shown, new CommandPayload { characterKey = "Azar", optionIndex = 2 }) != null,
            "both selectors may identify the same card");
        Assert(CampActions.ResolveCandidate(shown, new CommandPayload { characterKey = "Azar", optionIndex = 0 }) == null,
            "conflicting selectors are rejected");
        Assert(CampActions.ResolveCandidate(shown, new CommandPayload { characterKey = "Pressel" }) == null,
            "a key outside the displayed cards is rejected");
        Assert(CampActions.ResolveCandidate(shown, new CommandPayload { optionIndex = 1 }) == null,
            "a missing card at an index is rejected");
    }

    private static void Test_CampRecruitPartyEvidence()
    {
        var before = new[] { "Leryn", "MissChain" };
        Assert(CampActions.RecruitAdded(before, new[] { "Leryn", "MissChain", "Sizz" }, "Sizz"),
            "the exact selected character appended to the original party verifies recruitment");
        Assert(!CampActions.RecruitAdded(before, before, "Sizz"), "registration alone fails");
        Assert(!CampActions.RecruitAdded(before, new[] { "Leryn", "MissChain", "Azar" }, "Sizz"),
            "a different recruit fails");
        Assert(!CampActions.RecruitAdded(before, new[] { "Leryn", "Sizz" }, "Sizz"),
            "replacing an existing member fails");
        Assert(!CampActions.RecruitAdded(before, new[] { "Leryn", "MissChain", "Sizz", "Sizz" }, "Sizz"),
            "duplicate additions fail");
        Assert(!CampActions.RecruitAdded(before, new[] { "Leryn", "MissChain", "Leryn" }, "Leryn"),
            "a previously present character cannot verify a new recruit");
    }
}
