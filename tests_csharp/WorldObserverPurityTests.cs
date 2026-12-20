using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using ChronoArkGameBridge;
using GameDataEditor;
using Mono.Cecil;

internal static class WorldObserverPurityTests
{
    internal static void RunAll(Action<string, Action> run)
    {
        run("ObserverPurity_StartupSave", StartupSave);
        run("ObserverPurity_SparseSlots", SparseSlots);
        run("ObserverPurity_CampTransitions", CampTransitions);
        run("ObserverPurity_MapSkills", MapSkills);
        run("ObserverPurity_ShelfFailures", ShelfFailures);
        run("ObserverPurity_StoreRejectsCompactedShelf", CommandExecutorDynamicTests.RejectCompactedShelf);
        run("ObserverPurity_StoreRechecksExactBinding", CommandExecutorDynamicTests.RecheckStoreBinding);
        run("ObserverPurity_PublicChoices", PublicChoices);
        run("ObserverPurity_ChoiceRejectsDisabledOrShifted", ChoiceRejection);
        run("ObserverPurity_ChoiceLiveGuardBeforeInvoke", ChoiceLiveGuard);
        run("ObserverPurity_DialogueArrivalAndClick", DialogueArrival);
        run("ObserverPurity_HttpError", CommandExecutorDynamicTests.ObserverHttpError);
        run("ObserverPurity_SavedCandidates", SavedCandidates);
        run("ObserverPurity_MaskedPortrait", MaskedPortrait);
        run("ObserverPurity_PopupVisibility", PopupVisibility);
        run("ObserverPurity_PublicLabels", PublicLabels);
        run("ObserverPurity_FieldVisibility", FieldVisibility);
        run("ObserverPurity_NativeIL", NativeIL);
        run("ObserverPurity_CompiledIL", CompiledIL);
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static T Blank<T>()
    {
        return (T)FormatterServices.GetUninitializedObject(typeof(T));
    }

    private static void Set(object obj, string field, object value)
    {
        obj.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(obj, value);
    }

    private static void StartupSave()
    {
        var missing = WorldStateReader.DescribeDifficulty(WorldStateReader.ObservedDifficulty(null), 0, true);
        Check(missing.current == null && !missing.canChange && missing.available.Length == 0, "unknown save");
        var save = Blank<NewSaveData>();
        save.GameOptions.Difficulty = 2;
        var ready = WorldStateReader.DescribeDifficulty(WorldStateReader.ObservedDifficulty(save), 0, true);
        Check(ready.current == "expert" && ready.canChange, "loaded difficulty");
    }

    private static void SparseSlots()
    {
        var source = new[] { new SaveSlotDto { index = 8 }, null, new SaveSlotDto { index = 2 }, null };
        var sorted = WorldStateReader.OrderedSlots(source, s => s != null, s => s.index);
        Check(sorted.SequenceEqual(new[] { source[2], source[0] }) && source[0].index == 8, "sparse slot identities");
        Check(WorldStateReader.OrderedSlots(new SaveSlotDto[2], s => s != null, s => s.index).Length == 0,
            "empty slot scan");
    }

    private static void CampTransitions()
    {
        var run = Blank<TempSaveData>();
        Check(!CampActions.CampPartyReady(run), "missing party");
        run.Party = new List<Character> { Blank<Character>(), null };
        run.Party[0].KeyData = "hero";
        Check(!CampActions.CampPartyReady(run) && CampActions.ReadPartyKeys(run) == null, "partial roster");
        run.Party.RemoveAt(1);
        Check(CampActions.CampPartyReady(run), "ordinary run");
        run.SpRule = Blank<SR_AllRandom>();
        Check(!CampActions.CampPartyReady(run), "rule initializing");
        run.SpRule.RuleChange = Blank<GameRuleChange>();
        Check(CampActions.CampPartyReady(run), "initialized rule");
        var save = Blank<NewSaveData>();
        Check(!CampActions.MistUnlocked(null) && !CampActions.MistUnlocked(save), "missing unlock list");
        save.unlockList.UnlockSpecialRuleKey = new List<string> { null, "other" };
        Check(!CampActions.MistUnlocked(save), "unrelated unlock");
        save.unlockList.UnlockSpecialRuleKey.Add("BloodyMistLV4");
        Check(CampActions.MistUnlocked(save), "mist unlocked");
    }

    private static void MapSkills()
    {
        var member = Blank<Character>();
        member.KeyData = "hero";
        var card = Blank<CharInfoSkillData>();
        member.SkillDatas = new List<CharInfoSkillData> { card };
        member.BasicSkill = Blank<CharInfoSkillData>();
        Check(!WorldActionExecutor.MapSkillsReady(member), "missing skill data");
        var info = Blank<GDESkillData>();
        Set(info, "_KeyID", "skill");
        member.BasicSkill.SkillInfo = card.SkillInfo = info;
        Check(!WorldActionExecutor.MapSkillsReady(member), "missing category");
        var category = Blank<GDESkillCategoryData>();
        Set(category, "_key", "attack");
        Set(info, "_Category", category);
        Check(WorldActionExecutor.HasNonDefaultMapSkill(member), "ordinary map skill");
        member.SkillDatas.Add(null);
        Check(!WorldActionExecutor.HasNonDefaultMapSkill(member), "bad row after valid candidate");
        var rule = Blank<SR_AllRandom>();
        rule.SaveSkill = member.SkillDatas;
        Check(!WorldActionExecutor.LockRuleReady(rule), "partial lock list");
        member.SkillDatas.RemoveAt(1);
        Check(WorldActionExecutor.LockRuleReady(rule), "valid lock list");
        member.BasicSkill = null;
        Check(!WorldActionExecutor.MapSkillsReady(member), "missing basic");
    }

    private static void ShelfFailures()
    {
        var visited = new List<int>();
        Check(!WorldStateReader.ReadShelfRows(3, i => {
            visited.Add(i);
            if (i == 1) throw new InvalidOperationException("broken price");
            return true;
        }) && visited.SequenceEqual(new[] { 0, 1, 2 }), "continue past failed price");
        Check(!WorldStateReader.ReadShelfRows(3, i => i != 1) && WorldStateReader.ReadShelfRows(3, i => true),
            "missing item vs intact shelf");
        var store = new StoreStateDto();
        store.items.Add(new WorldItemDto());
        var shelf = new List<ItemBase>();
        Check(!WorldStateReader.ShelfMatches(store, null) && !WorldStateReader.ShelfMatches(store, shelf),
            "invalid or shifted shelf");
        shelf.Add(Blank<Item_Consume>());
        Check(WorldStateReader.ShelfMatches(store, shelf), "aligned shelf");
    }

    private static void PublicChoices()
    {
        Check(WorldStateReader.PublicEventLabel(" ", 2) == "Event 3" &&
            WorldStateReader.PublicEventLabel("Gate", 2) == "Gate", "anonymous and visible events");
        var snap = new WorldSnapshotDto { selectButtons = new SelectButtonsStateDto { clickNoCancel = true } };
        snap.selectButtons.options.Add(new SelectButtonOptionDto { index = 0, interactable = false });
        snap.selectButtons.options.Add(new SelectButtonOptionDto { index = 1, interactable = true, text = "Gate" });
        WorldStateReader.PopulateSelectButtonsActions(snap);
        var click = snap.availableWorldActions.Single();
        Check(click.commandType == "select_button_click" && click.label == "Gate" &&
            (int)click.payload["optionIndex"] == 1, "skip hidden click without renumbering");
    }

    private static void ChoiceRejection()
    {
        var snap = new WorldSnapshotDto { sceneMode = "select_buttons", selectButtons = new SelectButtonsStateDto() };
        var menu = snap.selectButtons.options;
        menu.Add(new SelectButtonOptionDto { index = 0, interactable = false });
        menu.Add(new SelectButtonOptionDto { index = 1, interactable = true });
        var payload = new CommandPayload { optionIndex = 0 };
        var disabled = WorldActionExecutor.ValidateSelection(snap, payload);
        Check(!disabled.triggered && disabled.httpStatusCode == 409 && disabled.errorCode == "BUTTON_NOT_INTERACTABLE",
            "direct submission of a disabled option must stop before native UI access");
        Check(WorldActionExecutor.ValidateSelection(snap, new CommandPayload { optionIndex = 1 }) == null,
            "enabled option keeps the original index");
        menu.RemoveAt(0);
        var shifted = WorldActionExecutor.ValidateSelection(snap, payload);
        Check(!shifted.triggered && shifted.httpStatusCode == 409 && shifted.errorCode == "BUTTON_NOT_INTERACTABLE",
            "an enabled successor cannot be clicked under a different public index");
        menu.Clear();
        Check(WorldActionExecutor.ValidateSelection(snap, payload).errorCode == "INVALID_OPTION_INDEX", "missing option");
    }

    private static void ChoiceLiveGuard()
    {
        using (var bridge = AssemblyDefinition.ReadAssembly(typeof(WorldStateReader).Assembly.Location))
        using (var unity = AssemblyDefinition.ReadAssembly(typeof(UnityEngine.UI.Button).Assembly.Location))
        {
            var reader = bridge.MainModule.GetType(typeof(WorldStateReader).FullName);
            var ready = Calls(reader, "SelectionReady");
            Check(ready.Any(c => c.EndsWith("::get_isActiveAndEnabled")) &&
                ready.Any(c => c.EndsWith("::IsInteractable")) && ready.Contains("WorldStateReader::PopupGraphicVisible"),
                "require enabled behaviour, parent CanvasGroup permission and a visible graphic");
            var selectable = unity.MainModule.GetType("UnityEngine.UI.Selectable");
            Check(selectable.Methods.Single(m => m.Name == "IsInteractable").Body.Instructions
                .Select(i => i.Operand).OfType<FieldReference>().Any(f => f.Name == "m_GroupsAllowInteraction"),
                "the shipped Unity IsInteractable honors parent groups");
            var executor = bridge.MainModule.GetType(typeof(WorldActionExecutor).FullName);
            var code = executor.Methods.Single(m => m.Name == "ExecSelectButtonClick").Body.Instructions;
            Func<string, int> offset = name => code.Single(i =>
                i.Operand is MethodReference && ((MethodReference)i.Operand).Name == name).Offset;
            int guard = offset("SelectionReady"), invoke = offset("Invoke");
            Check(offset("ValidateSelection") < guard && guard < invoke && code.Any(i => i.Offset > guard &&
                i.Offset < invoke && i.OpCode == Mono.Cecil.Cil.OpCodes.Ret), "both checks gate onClick.Invoke");
        }
    }

    private static void DialogueArrival()
    {
        var ui = Blank<DialogueUI>();
        Action<bool, bool, bool, string, string> sample = (printing, delay, noSkip, text, reason) =>
        {
            ui.NowPrinting = printing;
            ui.KeyDelayB = delay;
            ui.NoSkip = noSkip;
            ui.MaxText = text;
            var snap = new WorldSnapshotDto { sceneMode = "dialogue", dialogue = new DialogueStateDto { nowPrinting = printing },
                overworld = new OverworldMapDto { arrivalFocusBound = true,
                    failedGates = new List<string> { "no_interruption", "no_movement_lock" },
                    gates = new Dictionary<string, bool> { { "camera_settled", true } } } };
            WorldStateReader.BindDialogueAdvance(snap.dialogue, ui);
            WorldStateReader.PopulateDialogueActions(snap);
            var advance = snap.availableWorldActions.Single(a => a.commandType == "dialogue_advance");
            bool ready = reason == null;
            Check(advance.enabled == ready && advance.blockedReason == reason &&
                WorldActionExecutor.StageArrivalModal(snap) == ready, "dialogue publication and arrival: " + reason);
            var state = new WorldActionExecutor.DialogueProgressSnapshot { isActive = true, nativeHandle = ui,
                nowPrinting = printing, maxText = text };
            int clicks = 0;
            var result = WorldActionExecutor.AdvanceDialogue(snap, state, _ => clicks++, () => state);
            Check(ready ? clicks == 1 && result.triggered : clicks == 0 && !result.triggered &&
                result.httpStatusCode == 409 && result.errorCode == advance.blockedReason, "click gate: " + reason);
            Check(!StateSerializer.SerializeObject(snap).Contains("unrevealed"), "never publish the unfinished line");
        };
        sample(true, true, false, "unrevealed", "DIALOGUE_KEY_DELAY");
        sample(false, true, true, "unrevealed[end]", "DIALOGUE_KEY_DELAY");
        sample(true, false, true, "unrevealed", "DIALOGUE_NOT_SKIPPABLE");
        sample(true, false, false, null, "DIALOGUE_NOT_SKIPPABLE");
        sample(true, false, false, "", "DIALOGUE_NOT_SKIPPABLE");
        sample(true, false, false, "unrevealed[end]", "DIALOGUE_NOT_SKIPPABLE");
        sample(true, false, false, "unrevealed", null);
        sample(false, false, true, "unrevealed[end]", null);
        var choice = new WorldSnapshotDto { dialogue = new DialogueStateDto { isChoice = true } };
        WorldStateReader.PopulateDialogueActions(choice);
        Check(choice.decisionReadiness == "UNREADABLE_DECISION" && !choice.availableWorldActions.Any(),
            "no advance fallback while choices are unreadable");
    }

    private static void SavedCandidates()
    {
        var member = Blank<Character>();
        var party = new[] { member };
        var card = Blank<CharInfoSkillData>();
        Set(card, "_Seed", 42);
        card.SkillInfo = Blank<GDESkillData>();
        var category = Blank<GDESkillCategoryData>();
        Set(category, "_key", "attack");
        Set(card.SkillInfo, "_Category", category);
        Set(card.SkillInfo, "_KeyID", "skill");
        member.SkillDatas = new List<CharInfoSkillData> { null, card };
        Check(CampActions.HasEnforcementCandidate(party), "ordinary card");
        member.BasicSkill = Blank<CharInfoSkillData>();
        Set(member.BasicSkill, "_Seed", 42);
        Check(!CampActions.HasEnforcementCandidate(party), "basic copy");
        member.BasicSkill = null;
        card.SKillExtended = Blank<SkillEn_TauntTargetDamage>();
        Check(!CampActions.HasEnforcementCandidate(party), "already enhanced");
        card.SKillExtended = null;
        Set(card.SkillInfo, "_User", "LucyCurse");
        Check(!CampActions.HasEnforcementCandidate(party), "weak");
        Set(card.SkillInfo, "_User", "hero");
        Set(card.SkillInfo, "_KeyID", GDEItemKeys.Skill_S_SacrificeSkill);
        Check(!CampActions.HasEnforcementCandidate(party), "sacrifice");
        Set(card.SkillInfo, "_KeyID", "skill");
        Set(category, "_key", GDEItemKeys.SkillCategory_DefultSkill);
        Check(!CampActions.HasEnforcementCandidate(party) && !CampActions.HasEnforcementCandidate(null), "default or missing");
    }

    private static void MaskedPortrait()
    {
        var data = Blank<GDECharacterData>();
        Set(data, "_key", "identity");
        Set(data, "_name", "portrait");
        Set(data, "_SelectInfo", "summary");
        Set(data, "_PassiveName", "passive");
        var hidden = WorldStateReader.ReadPreRunCharacter(5, data, false, true, true);
        Check(hidden.index == 5 && hidden.locked && !hidden.selected && hidden.key == null && hidden.name == null &&
            hidden.role == null && hidden.passiveName == null && hidden.summary == null, "anonymous placeholder");
        var locked = WorldStateReader.ReadPreRunCharacter(6, data, true, false);
        Check(locked.key == "identity" && locked.name == "portrait" && locked.summary == null, "ordinary lock");
        var snap = new WorldSnapshotDto { preRun = new PreRunSelectDto() };
        snap.preRun.characters.Add(hidden);
        snap.preRun.characters.Add(locked);
        snap.preRun.characters.Add(WorldStateReader.ReadPreRunCharacter(7, data, false, false));
        WorldStateReader.PopulatePreRunActions(snap);
        var toggle = snap.availableWorldActions.Single(a => a.commandType == "pre_run_toggle_char");
        Check((int)toggle.payload["charIndex"] == 7, "only visible unlocked portrait is clickable");
    }

    private static void PopupVisibility()
    {
        Check(WorldStateReader.PopupGraphicVisible(true, true, false, 1f), "visible");
        Check(!WorldStateReader.PopupGraphicVisible(false, true, false, 1f) &&
            !WorldStateReader.PopupGraphicVisible(true, false, false, 1f) &&
            !WorldStateReader.PopupGraphicVisible(true, true, true, 1f) &&
            !WorldStateReader.PopupGraphicVisible(true, true, false, 0f), "inactive, canvas, clip, alpha");
    }

    private static void PublicLabels()
    {
        Check(WorldStateReader.OptionLabel("OK", 3) == "OK" && WorldStateReader.OptionLabel(" ", 3) == "Option 4",
            "button label");
        Check(WorldStateReader.FieldLabel("Shop", 1) == "Shop" && WorldStateReader.FieldLabel(null, 1) == "Object 2",
            "field label");
    }

    private static void FieldVisibility()
    {
        Check(WorldStateReader.SceneEventVisible(true, true, true) &&
            !WorldStateReader.SceneEventVisible(false, true, true) &&
            !WorldStateReader.SceneEventVisible(true, false, true) &&
            !WorldStateReader.SceneEventVisible(true, true, false), "hidden hatch, fog or invisible scene");
    }

    private static string[] Calls(TypeDefinition type, string method)
    {
        return type.Methods.Where(m => m.HasBody && (method == null || m.Name == method))
            .SelectMany(m => m.Body.Instructions).Select(i => i.Operand).OfType<MethodReference>()
            .Select(m => m.DeclaringType.Name + "::" + m.Name).ToArray();
    }

    private static void NativeIL()
    {
        var module = AssemblyDefinition.ReadAssembly(typeof(PlayData).Assembly.Location).MainModule;
        var allies = Calls(module.GetType("PlayData"), "get_Battleallys");
        Check(allies.Contains("GameObject::.ctor") && allies.Contains("Skill::CharToSkills") &&
            Calls(module.GetType("Skill"), "CharToSkills").Contains("Skill::CloneSkill") &&
            Calls(module.GetType("Skill"), "CloneSkill").Contains("CharInfoSkillData::.ctor") &&
            Calls(module.GetType("CharInfoSkillData"), ".ctor").Contains("Random::Range"), "native RNG path");
        var portrait = module.GetType("CharSelectButtonV2");
        Check(Calls(portrait, "Click").Contains("CharSelectButtonV2::get_IsGlich") &&
            Calls(portrait, "get_IsGlich").Contains("GameObject::get_activeSelf"), "native mask");
    }

    private static void CompiledIL()
    {
        var module = AssemblyDefinition.ReadAssembly(typeof(CampActions).Assembly.Location).MainModule;
        var camp = module.GetType(typeof(CampActions).FullName);
        var executor = module.GetType(typeof(WorldActionExecutor).FullName);
        var target = executor.Methods.Single(m => m.Name == "FindMapItemTarget").Body.Instructions;
        var align = target.Single(i => i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "FieldAllyAlign");
        var windows = target.Single(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "get_PartyWindow");
        Check(align.Offset < windows.Offset && target.Any(i => i.Offset > align.Offset && i.Offset < windows.Offset &&
            i.OpCode.FlowControl == Mono.Cecil.Cil.FlowControl.Cond_Branch), "guard native window getter");
        Check(!Calls(camp, "CanUseFacility").Contains("UIManager::get_GetIsdialogue"), "unsafe dialogue getter");
        var forbidden = new[] { "PlayData::get_Battleallys", "Skill::Init", "Skill::CloneSkill", "Skill::TempSkill",
            "Skill::CharToSkills", "CharInfoSkillData::CreateSkill", "CharInfoSkillData::.ctor", "Random::Range", "GameObject::.ctor" };
        Check(Calls(camp, "CanUseFacility").Contains("CampActions::HasEnforcementCandidate") &&
            !camp.NestedTypes.Concat(new[] { camp }).SelectMany(t => Calls(t, null)).Intersect(forbidden).Any(), "camp purity");
        var reader = module.GetType(typeof(WorldStateReader).FullName);
        Check(Calls(reader, "ReadDialogue").Contains("WorldStateReader::BindDialogueAdvance") &&
            Calls(reader, "BindDialogueAdvance").Contains("WorldStateReader::CanAdvanceDialogue") &&
            Calls(executor, "AdvanceDialogue").Contains("WorldStateReader::CanAdvanceDialogue"), "shared dialogue gate");
        Check(Calls(reader, "ReadIntroContinue").Contains("WorldStateReader::CurrentSaveData") &&
            !Calls(reader, "ReadStarterSkills").Contains("SaveManager::get_Difficalty"), "save transition guards");
        Check(Calls(reader, "SelectionReady").Contains("WorldStateReader::PopupGraphicVisible") &&
            Calls(reader, "ReadSelectButtons").Contains("WorldStateReader::SelectionReady"), "hidden selection button");
        Check(Calls(reader, "ReadStore").Contains("WorldStateReader::ReadShelfRows") &&
            Calls(reader, "PopulateStoreActions").Contains("WorldStateReader::ShelfMatches"), "shelf guards connected");
        var nativeStore = executor.NestedTypes.Single(t => t.Name == "UnityNativeStorePrimitives");
        Check(Calls(nativeStore, "TryReadStoreItem").Contains("WorldStateReader::ReadCheckoutShelf") &&
            Calls(reader, "ReadCheckoutShelf").Contains("WorldStateReader::ReadStore") &&
            Calls(reader, "ReadCheckoutShelf").Contains("WorldStateReader::ShelfMatches") &&
            Calls(nativeStore, "CollectActiveSellButtons").Contains("WorldStateReader::ReadShelfRows"),
            "native execution must use the complete observed shelf");
        Check(Calls(reader, "ReadPreRun").Contains("CharSelectButtonV2::get_IsGlich"), "mask connected");
        Check(Calls(reader, "ReadWorldSkillOptions").Contains("WorldStateReader::PopupGraphicVisible") &&
            Calls(reader, "ReadButtonDtos").Contains("WorldStateReader::PopupGraphicVisible"), "popup guards connected");
        Check(Calls(reader, "ReadFieldObjects").Contains("WorldStateReader::VisibleSceneEvent") &&
            Calls(reader, "VisibleSceneEvent").Contains("WorldStateReader::IsTileEventVisible"), "scene guards connected");
        foreach (string method in new[] { "ReadButtonDtos", "ReadFieldObjects", "PopulateFieldObjectActions", "PopulateOverworldActions" })
            Check(!Calls(reader, method).Contains("Object::get_name"), method + " exposes native name");
    }
}

namespace ChronoArkGameBridge
{
    // The original checkout fixtures predate storeDetail and model a button and
    // its item as one object. Supply their missing observation at capture time,
    // in the offline assembly only. Never repair an explicitly supplied shelf.
    internal sealed partial class WorldActionExecutor
    {
        internal WorldActionExecutor(MainThreadDispatcher dispatcher, Func<WorldSnapshotDto> captureWorldOnMainThread,
            Action<string> log, INativeStorePrimitives storePrimitives, int settlePollMs, int settleMaxWaitMs)
            : this(dispatcher, captureWorldOnMainThread, log, levelUpPrimitives: null,
                storePrimitives: storePrimitives, settlePollMs: settlePollMs, settleMaxWaitMs: settleMaxWaitMs)
        {
            var fixture = CommandExecutorDynamicTests.LegacyShelf(storePrimitives);
            if (fixture == null) return;
            this.storePrimitives = fixture;
            this.captureWorldOnMainThread = () => fixture.Observe(captureWorldOnMainThread());
        }
    }
}

public static partial class CommandExecutorDynamicTests
{
    internal static ShelfFixture LegacyShelf(WorldActionExecutor.INativeStorePrimitives store)
    {
        return store is FakeStorePrimitives || store is CommerceStore ? new ShelfFixture(store) : null;
    }

    internal sealed class ShelfFixture : WorldActionExecutor.INativeStorePrimitives
    {
        private readonly WorldActionExecutor.INativeStorePrimitives shop;
        internal Action<WorldActionExecutor.StoreItemSnapshot> onRecheck;
        internal int reads;

        internal ShelfFixture(WorldActionExecutor.INativeStorePrimitives shop) { this.shop = shop; }

        internal WorldSnapshotDto Observe(WorldSnapshotDto snap)
        {
            if (snap == null || snap.storeDetail != null) return snap;
            var source = shop as FakeStorePrimitives ?? ((CommerceStore)shop).Shop;
            var detail = new StoreStateDto { subMode = "buy", gold = source.Gold };
            foreach (var row in source.SellItems)
                detail.items.Add(new WorldItemDto { index = detail.items.Count, stackCount = row.StackCount,
                    price = row.UnitPrice, soldOut = row.SoldOut });
            snap.storeDetail = detail;
            return snap;
        }

        public bool IsStoreBuyActive() { return shop.IsStoreBuyActive(); }
        public int GetActiveStoreItemCount() { return shop.GetActiveStoreItemCount(); }
        public bool TryReadStoreItem(int index, out WorldActionExecutor.StoreItemSnapshot item, out string error)
        {
            if (!shop.TryReadStoreItem(index, out item, out error)) return false;
            item.nativeBuyWindow = shop;
            item.nativeItemButton = item.nativeItemRef;
            if (++reads == 2 && onRecheck != null) onRecheck(item);
            return true;
        }
        public bool TryReadGold(out int gold, out string error) { return shop.TryReadGold(out gold, out error); }
        public bool TryReadDeliverySnapshot(WorldActionExecutor.StoreItemSnapshot target,
            out WorldActionExecutor.StoreDeliverySnapshot state, out string error)
        {
            return shop.TryReadDeliverySnapshot(target, out state, out error);
        }
        public void InvokeNativeStoreBuyRaw(WorldActionExecutor.StoreItemSnapshot target) { shop.InvokeNativeStoreBuyRaw(target); }
    }

    internal static void RejectCompactedShelf()
    {
        // Simulate [null, valid] where a buggy primitive would map option 0 to the second row.
        foreach (var fault in new[] { "cleared", "missing", "tab", "hole", "shifted", "price", "key", "count" })
        {
            var shop = new FakeStorePrimitives();
            shop.SellItems.Add(new FakeStorePrimitives.FakeStoreItem { Key = "private-key", UnitPrice = 25 });
            var fixture = new ShelfFixture(shop);
            var snap = fixture.Observe(shop.CaptureSnapshot());
            var rows = snap.storeDetail.items;
            if (fault == "cleared") rows.Clear();
            if (fault == "missing") snap.storeDetail = null;
            if (fault == "tab") snap.storeDetail.subMode = "identify";
            if (fault == "hole") rows.Insert(0, null);
            if (fault == "shifted") rows[0].index = 1;
            if (fault == "price") rows[0].price++;
            if (fault == "key") rows[0].key = "different";
            if (fault == "count") rows.Add(new WorldItemDto { index = 1, price = 25, stackCount = 1 });
            var result = CommerceBuy(fixture, () => snap, 409);
            Assert(result.status == CommandStatus.Rejected && shop.NativeBuyCalls == 0 && shop.Gold == 500 &&
                shop.Inventory.Count == 0 && shop.SellItems.Single().StackCount == 1 &&
                !StateSerializer.SerializeObject(result).Contains("private-key"), "no checkout or disclosure: " + fault);
            if (fault == "cleared" || fault == "missing")
                Assert(fixture.reads == 0 && result.errorCode == "STORE_SHELF_INCOMPLETE", "no compressed index lookup");
        }
    }

    internal static void RecheckStoreBinding()
    {
        foreach (var change in new[] { "window", "button", "item", "quote", "stock", "throw", "stable" })
        {
            var shop = new FakeStorePrimitives();
            shop.SellItems.Add(new FakeStorePrimitives.FakeStoreItem { Key = "unidentified", UnitPrice = 25 });
            var fixture = new ShelfFixture(shop);
            fixture.onRecheck = item =>
            {
                if (change == "window") item.nativeBuyWindow = new object();
                if (change == "button") item.nativeItemButton = new object();
                if (change == "item") item.nativeItemRef = new object();
                if (change == "quote") item.unitPrice++;
                if (change == "stock") item.stackCount++;
                if (change == "throw") throw new InvalidOperationException("broken recheck");
            };
            bool stable = change == "stable";
            var result = CommerceBuy(fixture, () => fixture.Observe(shop.CaptureSnapshot()), stable ? 200 : 409);
            Assert(fixture.reads == 2 && shop.NativeBuyCalls == (stable ? 1 : 0) &&
                (stable ? result.ok && shop.Gold == 475 : result.status == CommandStatus.Rejected &&
                result.errorCode == "STORE_ITEM_UNREADABLE" && shop.Gold == 500), "last shelf check: " + change);
        }
    }

    internal static void ObserverHttpError()
    {
        const string secret = @"C:\private\EventKey_123";
        var dispatcher = new MainThreadDispatcher();
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var server = new LocalHttpServer(dispatcher, null, null, null, null,
            () => { throw new InvalidOperationException(secret); }, null, null, log.Enqueue);
        try
        {
            Assert(server.Start(RandomTestPort()), "start isolated test listener");
            using (var client = SendHostRequest(server.BoundPort, "GET /decision-snapshot"))
            using (var reader = new System.IO.StreamReader(client.GetStream()))
            {
                Assert(System.Threading.SpinWait.SpinUntil(() => dispatcher.PendingCount == 1, 3000), "queued read");
                dispatcher.Drain();
                Assert(reader.ReadLine().StartsWith("HTTP/1.1 500 "), "unexpected status");
                while (!string.IsNullOrEmpty(reader.ReadLine())) { }
                string body = reader.ReadToEnd();
                var json = Newtonsoft.Json.Linq.JObject.Parse(body);
                Assert((string)json["errorCode"] == "INTERNAL_ERROR" && !(bool)json["retryable"] &&
                    (string)json["message"] == "The server could not complete the request." &&
                    !body.Contains("EventKey_123") && !body.Contains("InvalidOperationException"), "unsafe 500");
                Assert(log.Any(line => line.Contains(secret)), "missing private diagnostic");
            }
        }
        finally
        {
            server.Stop();
            dispatcher.StopAccepting();
        }
    }
}
