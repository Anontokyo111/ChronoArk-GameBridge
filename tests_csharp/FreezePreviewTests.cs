using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using ChronoArkGameBridge;
using Mono.Cecil;
using Mono.Cecil.Cil;

public static partial class CommandExecutorDynamicTests
{
    private static T FreezeFixture<T>() where T : class
    {
        return (T)FormatterServices.GetUninitializedObject(typeof(T));
    }

    private static void Test_ProgramMasterFreezePreview()
    {
        Run("Tooltip_RebuiltDefinitions", Test_RebuiltDefinitions);
        Run("Tooltip_RenderedPanel", Test_RenderedPanel);
        Run("Tooltip_PassiveIconBinding", Test_PassiveIconBinding);
        Run("Tooltip_BoundSkillStatFallback", Test_BoundSkillStatFallback);
        Run("Tooltip_BoundSkillNativeGuard", Test_BoundSkillNativeGuard);
        Run("ObserverPurity_MistDisclosure", Test_MistDisclosure);
        Run("Equipment_UnknownInventoryPrivacy", Test_UnknownInventoryPrivacy);
        Run("ObserverPurity_BoundStatus", Test_BoundStatus);
        Run("ObserverPurity_BoundExtension", Test_BoundExtension);
        Run("ObserverPurity_StaticDescriptions", Test_StaticDescriptions);
        Run("ObserverPurity_PublicMarkerAndLabel", Test_PublicMarkerAndLabel);
        Run("ObserverPurity_CompiledReadPaths", Test_CompiledReadPaths);
        Run("ObserverPurity_LoopFloorNeverWritesSave", Test_ObserverLoopFloor);
        Run("ObserverPurity_ClearMapNeverOpensDoor", Test_ObserverClearMap);
        Run("ObserverPurity_PlusSkillViewRefusesRngPath", Test_ObserverPlusSkill);
        Run("ObserverPurity_BuffUpdateChecksGlobalEquipment", Test_ObserverEquipment);
        Run("ObserverPurity_LiveBuffRejectsItemsAndCaution", Test_ObserverBuffItems);
        Run("ObserverPurity_LiveBuffRequiresBaseDescriptionAndFreshStats", Test_ObserverBuffDescription);
        Run("ObserverPurity_SelectorRedactsUnboundRows", Test_ObserverUnboundItems);
        Run("ObserverPurity_SelectorPreservesBoundChoices", Test_ObserverBoundItems);
        Run("ObserverPurity_CompiledObserverGuards", Test_CompiledObserverGuards);

        var ally = FreezeFixture<BattleAlly>();
        var boss = FreezeFixture<BattleEnemy>();
        var other = FreezeFixture<BattleEnemy>();
        ally.Info = FreezeFixture<Character>();
        boss.Info = FreezeFixture<Character>();
        other.Info = FreezeFixture<Character>();
        var skill = FreezeFixture<Skill>();
        skill.Master = ally;
        var ext = FreezeFixture<S_ProgramMaster_1_Select>();
        ext.MySkill = skill;
        ext.MasterChar = boss;
        var source = FreezeFixture<S_ProgramMaster_1>();
        source.MyChar = boss.Info;
        source.MySkill = FreezeFixture<Skill>();
        source.MySkill.Master = boss;
        bool invoked = false;
        SkillButton.SkillClickDel ui = delegate(SkillButton _) { invoked = true; };
        SkillButton.SkillClickDel click = ui;
        click += source.Del;
        click += ui;
        Assert(SkillPreviewSafety.FreezeBinding(skill, ext, ally, boss, click) && !invoked,
            "Reading a combined selector callback must not execute a click.");
        Assert(!SkillPreviewSafety.FreezeBinding(skill, ext, ally, boss, ui),
            "A generic selector is not a freeze handoff.");
        Assert(!SkillPreviewSafety.FreezeBinding(skill, ext, ally, boss, click + click),
            "Reject duplicate freeze callbacks.");
        Assert(!SkillPreviewSafety.FreezeBinding(skill, ext, other, boss, click),
            "A stale displayed recipient cannot borrow the original option.");
        ext.MasterChar = other;
        Assert(!SkillPreviewSafety.FreezeBinding(skill, ext, ally, other, click) &&
            !SkillPreviewSafety.FreezeBinding(skill, ext, ally, boss, click),
            "The description caster and the click source must still be the same boss.");
        ext.MasterChar = boss;
        ext.MySkill = FreezeFixture<Skill>();
        Assert(!SkillPreviewSafety.FreezeBinding(skill, ext, ally, boss, click), "Reject a recycled extension.");

        var last = typeof(Character).GetField("getstat_BeforeFrameCount", BindingFlags.Instance | BindingFlags.NonPublic);
        ally.Info.G_get_stat = FreezeFixture<Stat>();
        boss.Info.G_get_stat = FreezeFixture<Stat>();
        ally.Info.G_get_stat.maxhp = 12;
        boss.Info.G_get_stat.maxhp = 99;
        last.SetValue(ally.Info, 1);
        last.SetValue(boss.Info, 1);
        Assert(SkillPreviewSafety.FreshFreezePair(ally.Info, boss.Info, 180), "Both caches are 179 frames old.");
        last.SetValue(boss.Info, 0);
        Assert(!SkillPreviewSafety.FreshFreezePair(ally.Info, boss.Info, 180), "The caster would refresh.");
        last.SetValue(boss.Info, 1);
        last.SetValue(ally.Info, 0);
        Assert(!SkillPreviewSafety.FreshFreezePair(ally.Info, boss.Info, 180), "The displayed ally would refresh.");
        last.SetValue(ally.Info, 1);
        ally.Info.G_get_stat.maxhp = 0;
        Assert(!SkillPreviewSafety.FreshFreezePair(ally.Info, boss.Info, 180), "Uninitialized max HP.");
        ally.Info.G_get_stat.maxhp = 12;
        boss.Info.G_get_stat = null;
        Assert(!SkillPreviewSafety.FreshFreezePair(ally.Info, boss.Info, 180), "Missing caster stats.");
        Assert(!SkillPreviewSafety.ReviewedInit(typeof(Buff).Module.ModuleVersionId, "B_ProgramMaster_1_Select_T", true),
            "The generic hand, fixed ability and world preview paths must still refuse this override.");
    }

    private static void Test_BoundSkillStatFallback()
    {
        var actor = ObserverActor<BattleAlly>();
        var master = ObserverActor<BattleAlly>();
        actor.Info.Hp = 7;
        master.Recovery = 5;
        var skill = FreezeFixture<Skill>();
        skill.Master = master;
        skill.MySkill = FreezeFixture<GameDataEditor.GDESkillData>();
        skill.AllExtendeds = new List<Skill_Extended>();
        skill.MySkill.GetType().GetField("_Description", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(skill.MySkill, "<b>Passive</b>");
        var hand = new HandCardDto { instanceId = 17 };
        var last = typeof(Character).GetField("getstat_BeforeFrameCount", BindingFlags.NonPublic | BindingFlags.Instance);
        Action<bool, string> check = (fresh, message) =>
        {
            foreach (var row in new[] { hand, null })
            {
                var result = PlayerTooltip.BoundSkillFallback(skill, "Bound", actor, row, 200);
                if (fresh) Assert(result == null, "allow native preview: " + message);
                else
                {
                    var json = Newtonsoft.Json.Linq.JObject.FromObject(result);
                    Assert((string)json["source"] == "base_description" && (string)json["text"] == "Passive" &&
                        (row == null ? json["instanceId"] == null : (int)json["instanceId"] == 17),
                        "preserve passive description and hand identity: " + message);
                }
            }
            Assert(actor.Info.Hp == 7 && master.Recovery == 5, "preview mutated HP/recovery: " + message);
        };
        last.SetValue(actor.Info, 21);
        last.SetValue(master.Info, 21);
        check(true, "both 179 frames");
        last.SetValue(master.Info, 20);
        check(false, "only master expired");
        skill.Master = actor;
        check(true, "same displayed actor and master");
        last.SetValue(actor.Info, 20);
        check(false, "same actor expired");
        skill.Master = master;
        last.SetValue(master.Info, 21);
        check(false, "only actor expired");
        last.SetValue(actor.Info, 21);
        actor.Info.G_get_stat.maxhp = 0;
        check(false, "zero max HP");
        actor.Info.G_get_stat.maxhp = 12;
        master.Info.G_get_stat = null;
        check(false, "missing master cache");
        master.Info = null;
        check(false, "missing master info");
    }

    private static void Test_BoundSkillNativeGuard()
    {
        using (var game = AssemblyDefinition.ReadAssembly(typeof(Character).Assembly.Location))
        using (var bridge = AssemblyDefinition.ReadAssembly(typeof(PlayerTooltip).Assembly.Location))
        {
            var native = game.MainModule.GetType("ToolTipWindow").Methods.Single(m => m.Name == "SkillToolTip");
            Assert(native.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().Any(m =>
                m.DeclaringType.Name == "BattleChar" && m.Name == "get_GetStat"), "native tooltip reads actor stats");
            var writes = game.MainModule.GetType("Character").Methods.Single(m => m.Name == "GetStatUpdate")
                .Body.Instructions.Where(i => i.OpCode == OpCodes.Stfld).Select(i => ((FieldReference)i.Operand).Name);
            Assert(writes.Contains("Hp") && writes.Contains("Recovery"), "cache miss has live side effects");
            var render = bridge.MainModule.GetType(typeof(PlayerTooltip).FullName).Methods
                .Single(m => m.Name == "RenderBoundSkill").Body.Instructions;
            Func<string, int> position = name => render.Single(i =>
                i.Operand is MethodReference && ((MethodReference)i.Operand).Name == name).Offset;
            int frame = position("get_frameCount"), guard = position("BoundSkillFallback"), call = position("SkillToolTip");
            Assert(frame < guard && guard < call && render.Any(i => guard < i.Offset && i.Offset < call &&
                i.OpCode == OpCodes.Ret), "return fallback before calling native SkillToolTip");
        }
    }

    private static void Test_RebuiltDefinitions()
    {
        var skill = FreezeFixture<Skill>();
        var original = skill.MySkill = FreezeFixture<GameDataEditor.GDESkillData>();
        Assert(PlayerTooltip.SameDefinition(skill, original), "Original binding is valid.");
        skill.MySkill = FreezeFixture<GameDataEditor.GDESkillData>();
        Assert(!PlayerTooltip.SameDefinition(skill, original), "Replacement with the same defaults is stale.");
        skill.MySkill = null;
        Assert(!PlayerTooltip.SameDefinition(skill, null) && !PlayerTooltip.SameDefinition(skill, original),
            "Missing definitions must fail before Unity access.");
        var data = FreezeFixture<GameDataEditor.GDEBuffData>();
        Assert(PlayerTooltip.SameBuffDefinition(data, data) &&
            !PlayerTooltip.SameBuffDefinition(FreezeFixture<GameDataEditor.GDEBuffData>(), data) &&
            !PlayerTooltip.SameBuffDefinition(null, data), "Reject replaced and removed buff definitions.");
    }

    private static void Test_RenderedPanel()
    {
        Assert(PlayerTooltip.Rendered(.2f, .5f, false), "Translucent visible text is readable.");
        Assert(!PlayerTooltip.Rendered(0, 1, false) && !PlayerTooltip.Rendered(1, 0, false) &&
            !PlayerTooltip.Rendered(1, 1, true) && !PlayerTooltip.Rendered(float.NaN, 1, false),
            "Reject transparent, inherited-transparent, culled or invalid graphics.");
        using (var assembly = AssemblyDefinition.ReadAssembly(typeof(PlayerTooltip).Assembly.Location))
        {
            var type = assembly.MainModule.GetType(typeof(PlayerTooltip).FullName);
            var calls = type.Methods.Single(m => m.Name == "ReadPanel").Body.Instructions
                .Select(i => i.Operand).OfType<MethodReference>().Select(m => m.Name).ToList();
            Assert(calls.Count(n => n == "VisibleGraphic") >= 2 && calls.Contains("MatchingSkillPanel"),
                "Filter lines and main text, then recheck panel identity.");
        }
    }

    private static void Test_PassiveIconBinding()
    {
        using (var assembly = AssemblyDefinition.ReadAssembly(typeof(PlayerTooltip).Assembly.Location))
        {
            var type = assembly.MainModule.GetType(typeof(PlayerTooltip).FullName);
            Func<string, List<string>> calls = name => type.Methods.Single(m => m.Name == name).Body.Instructions
                .Select(i => i.Operand).OfType<MethodReference>().Select(m => m.Name).ToList();
            var body = calls("BuffText");
            Assert(body.Contains("StatusVisible") && body.IndexOf("VisibleIcon") >= 0 &&
                body.IndexOf("VisibleIcon") < body.IndexOf("get_Description") &&
                body.LastIndexOf("VisibleIcon") > body.IndexOf("get_Description"), "Gate both sides of passive reads.");
            var icon = calls("VisibleIcon");
            Assert(icon.Contains("VisibleGraphic") && icon.Contains("ReferenceEquals") &&
                !icon.Contains("get_raycastTarget"), "Require a visible matching icon even for non-interactive reads.");
        }
    }

    private static void Test_MistDisclosure()
    {
        var meta = new RunMetaDto();
        var mist = FreezeFixture<BloodyMist>();
        mist.Level = 2;
        mist.Level3_Option = 1;
        mist.Level4DoubleBoss = true;
        WorldStateReader.ReadPublicMist(meta, mist);
        var json = Newtonsoft.Json.Linq.JObject.Parse(StateSerializer.SerializeObject(meta));
        Assert(json["bloodMistLevel3Option"].Type == Newtonsoft.Json.Linq.JTokenType.Null &&
            json["bloodMistLevel4DoubleBoss"].Type == Newtonsoft.Json.Linq.JTokenType.Null, "Hide stale future values.");
        mist.Level = 3;
        mist.Level3_Option = -1;
        WorldStateReader.ReadPublicMist(meta, mist);
        Assert(meta.bloodMistLevel3Option == null, "Selection is pending.");
        mist.Level3_Option = 0;
        WorldStateReader.ReadPublicMist(meta, mist);
        Assert(meta.bloodMistLevel3Option == 0 && meta.bloodMistLevel4DoubleBoss == null, "Zero is a real choice.");
        mist.Level = 4;
        mist.Level3_Option = 1;
        mist.Level4DoubleBoss = false;
        WorldStateReader.ReadPublicMist(meta, mist);
        Assert(meta.bloodMistLevel3Option == 1 && meta.bloodMistLevel4DoubleBoss == null, "Second fight has not begun.");
        mist.Level4DoubleBoss = true;
        WorldStateReader.ReadPublicMist(meta, mist);
        Assert(meta.bloodMistLevel4DoubleBoss == true, "Publish the revealed fight.");
    }

    private static void Test_UnknownInventoryPrivacy()
    {
        var run = FreezeFixture<TempSaveData>();
        run.Passive_Itembase = new List<ItemBase>();
        var item = new Item_Equip { itemkey = "secretA", Curse = new EquipCurse(),
            Enchant = new ItemEnchant { Name = "Hidden" } };
        var a = WorldStateReader.ReadItem(item, "inventory", 0, run);
        item.itemkey = "secretB";
        var b = WorldStateReader.ReadItem(item, "inventory", 0, run);
        Assert(!a.identified && !a.equipable && a.equipLocked == null && !a.usable &&
            StateSerializer.SerializeObject(a) == StateSerializer.SerializeObject(b), "Hidden keys must be indistinguishable.");
        var owner = FreezeFixture<Character>();
        owner.Equip = new List<ItemBase> { item };
        run.Party = new List<Character> { owner };
        item.MyData = FreezeFixture<GameDataEditor.GDEItem_EquipData>();
        typeof(GameDataEditor.IGDEData).GetField("_key", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(item.MyData, "secretB");
        item.Enchant.CurseEnchant = true;
        var worn = WorldStateReader.ReadItem(item, "equip", 0, run);
        Assert(worn.equipLocked == true && worn.key == null && !worn.identified,
            "A worn curse exposes the removal lock without exposing the item.");
        run.Passive_Itembase = null;
        Assert(WorldStateReader.ReadItem(item, "inventory", 0, run).equipLocked == null,
            "An identification failure cannot reveal lock details.");
    }

    private static void Test_BoundStatus()
    {
        var data = FreezeFixture<GameDataEditor.GDEBuffData>();
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var lines = new List<string>();
        data.GetType().GetField("_Name", flags).SetValue(data, "Bound");
        data.GetType().GetField("_Description", flags).SetValue(data, "Existing text");
        PlayerTooltip.AddStatus(null, lines, false, null);
        PlayerTooltip.AddStatus(null, lines, false, data);
        Assert(lines.Count == 0, "Missing definitions or keys must be omitted.");
        typeof(GameDataEditor.IGDEData).GetField("_key", flags).SetValue(data, "fixture");
        PlayerTooltip.AddStatus(null, lines, false, data);
        Assert(lines.Single().Contains("Bound") && lines.Single().Contains("Existing text"),
            "Read the existing definition even when no database is available.");
        data.GetType().GetField("_Hide", flags).SetValue(data, true);
        PlayerTooltip.AddStatus(null, lines, true, data);
        Assert(lines.Count == 1, "Hidden status must stay hidden.");
    }

    private static void Test_BoundExtension()
    {
        var ext = FreezeFixture<Leryn_8_Ex>();
        var entries = new List<Skill_Extended> { ext };
        Assert(!SkillPreviewSafety.ReviewedHandExtension(entries), "Missing definition must not trigger a load.");
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        ext.Data = FreezeFixture<GameDataEditor.GDESkillExtendedData>();
        typeof(GameDataEditor.IGDEData).GetField("_key", flags).SetValue(ext.Data,
            GameDataEditor.GDEItemKeys.SkillExtended_Leryn_8_Ex);
        ext.Data.GetType().GetField("_ClassName", flags).SetValue(ext.Data, "Leryn_8_Ex");
        Assert(SkillPreviewSafety.ReviewedHandExtension(entries) ==
            LocalBuffInitializers.IsReviewedModule(typeof(Buff).Module.ModuleVersionId), "Require a reviewed binding.");
        entries.Add(ext);
        Assert(!SkillPreviewSafety.ReviewedHandExtension(entries), "Ambiguous binding must fail closed.");
    }

    private sealed class DescriptionTrap : Item_Consume
    {
        public bool known;
        public bool called;
        public override bool IsIdentify { get { return known; } }
        public override string GetName { get { return "Potion"; } }
        public override string GetDescription { get { called = true; return "private"; } }
    }

    private static void Test_StaticDescriptions()
    {
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var item = FreezeFixture<DescriptionTrap>();
        item.itemkey = "test";
        item.Data = FreezeFixture<GameDataEditor.GDEItem_ConsumeData>();
        item.Data.GetType().GetField("_Description", flags).SetValue(item.Data, "<b>Base</b>");
        Assert(WorldStateReader.ReadItem(item, "item", 0, null).description == null, "Unknown item leaks no text.");
        item.known = true;
        Assert(WorldStateReader.ReadItem(item, "item", 0, null).description == "Base" && !item.called,
            "Identified items use cleaned static text without virtual dispatch.");
        var active = FreezeFixture<Item_Active>();
        Assert(WorldStateReader.StaticItemDescription(active) == null, "Missing active data is unavailable.");
        active.Data = FreezeFixture<GameDataEditor.GDEItem_ActiveData>();
        active.Data.GetType().GetField("_Description", flags).SetValue(active.Data, "Active");
        Assert(WorldStateReader.StaticItemDescription(active) == "Active", "Active items need no use script.");
    }

    private static void Test_PublicMarkerAndLabel()
    {
        Assert(WorldStateReader.NearbyLabel("<b>Chest</b>") == "Chest" &&
            WorldStateReader.NearbyLabel(null) == "Interactable" &&
            WorldStateReader.NearbyLabel("<b> </b>") == "Interactable", "Only public labels survive.");
        Assert(WorldStateReader.ProjectMapMarker(1, 2, false, true, "ground") != null &&
            WorldStateReader.ProjectMapMarker(1, 2, true, false, "event") != null &&
            WorldStateReader.ProjectMapMarker(1, 2, false, true, null) == null &&
            WorldStateReader.ProjectMapMarker(1, 2, false, false, "ground") == null,
            "Only visible icons on enabled or preview markers are public.");
    }

    private static void Test_CompiledReadPaths()
    {
        using (var assembly = AssemblyDefinition.ReadAssembly(typeof(WorldStateReader).Assembly.Location))
        {
            var module = assembly.MainModule;
            var reader = module.GetType(typeof(WorldStateReader).FullName);
            var calls = module.GetTypes().Where(t => t.FullName.StartsWith(typeof(PlayerTooltip).FullName) ||
                t.FullName.StartsWith(typeof(SkillPreviewSafety).FullName) ||
                t.FullName.StartsWith(reader.FullName)).SelectMany(t => t.Methods).Where(m => m.HasBody)
                .SelectMany(m => m.Body.Instructions).Select(i => i.Operand).OfType<MethodReference>().ToList();
            Assert(!calls.Any(m => m.Name == ".ctor" && (m.DeclaringType.Name == "GDEBuffData" ||
                m.DeclaringType.Name == "GDESkillExtendedData")), "No observer definition construction.");
            Assert(!calls.Any(m => m.Name == "get_GetDescription" || m.Name == "DescExtended"),
                "No dynamic item description dispatch.");
            Func<string, List<string>> methods = name => reader.Methods.Single(m => m.Name == name)
                .Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().Select(m => m.Name).ToList();
            var marker = methods("ReadMapMarker");
            Assert(marker.Count(m => m == "VisibleUi") == 2 && marker.Contains("ReadVisibleSprite") &&
                !marker.Contains("get_activeSelf"), "Require hierarchy, alpha and clipping checks.");
            var projection = methods("ReadNearbyInteractable");
            var nearby = methods("VisibleNearbyEvent");
            Assert(methods("ReadOverworld").Contains("ReadNearbyInteractable") &&
                projection.Contains("VisibleNearbyEvent") && projection.Contains("NearbyLabel") &&
                !projection.Contains("get_name") && !methods("NearbyLabel").Contains("get_name") &&
                nearby.Contains("IsTileEventVisible") && nearby.Contains("ReadTileEvent") &&
                nearby.Contains("VisibleEvent"), "Require visible bound events and never read Unity names.");
        }
    }

    private static void Test_ObserverLoopFloor()
    {
        var data = FreezeFixture<NewSaveData>();
        data.GameOptions.Difficulty = 2;
        data.TimeMoney = 37;
        var meta = new RunMetaDto();
        var econ = new EconomyDto();
        WorldStateReader.ReadSaveMeta(null, meta, econ);
        Assert(meta.loopNum == 0, "No save must not manufacture a loop number.");
        foreach (int value in new[] { 0, 498, 499, 500, 708 })
        {
            data.LoopNum = value;
            WorldStateReader.ReadSaveMeta(data, meta, econ);
            Assert(meta.loopNum == (value <= 499 ? 499 : value) && data.LoopNum == value,
                "Display the native floor without persisting it for " + value);
            Assert(meta.difficulty == 2 && econ.timeMoney == 37, "Keep the same save's difficulty and currency.");
        }
    }

    private static void Test_ObserverClearMap()
    {
        var stage = FreezeFixture<StageSystem>();
        stage.Map = FreezeFixture<HexMap>();
        foreach (bool ready in new[] { true, false })
        {
            stage.CanNextStage = ready;
            stage.Map.DoorOpen = !ready;
            var map = WorldStateReader.ReadOverworldSummary(stage);
            Assert(map.clearMap == ready && map.canNextStage == ready && stage.Map.DoorOpen == !ready,
                "Progress and the physical door are independent for CanNextStage=" + ready);
        }
    }

    private static void Test_ObserverPlusSkill()
    {
        var skill = FreezeFixture<Skill>();
        skill.MySkill = FreezeFixture<GameDataEditor.GDESkillData>();
        skill.AllExtendeds = new List<Skill_Extended>();
        var field = skill.MySkill.GetType().GetField("_PlusSkillView", BindingFlags.NonPublic | BindingFlags.Instance);
        foreach (string key in new[] { null, "", " ", "S_ProgramMaster_1_Select" })
        {
            field.SetValue(skill.MySkill, key);
            Assert(SkillPreviewSafety.SafeToRender(skill) == string.IsNullOrEmpty(key),
                "Only null and empty skip the native temporary skill constructor.");
        }
    }

    private static T ObserverActor<T>() where T : BattleChar
    {
        var actor = FreezeFixture<T>();
        actor.Info = FreezeFixture<Character>();
        actor.Info.Equip = new List<ItemBase>();
        actor.Info.G_get_stat = FreezeFixture<Stat>();
        actor.Info.G_get_stat.maxhp = 12;
        return actor;
    }

    private sealed class ObserverCurse : EquipCurse, IP_BuffUpdate
    {
        public void BuffUpdate(Buff buff) { throw new Exception("Listener must never run."); }
    }

    private static void Test_ObserverEquipment()
    {
        var battle = FreezeFixture<BattleSystem>();
        var owner = ObserverActor<BattleAlly>();
        var peer = ObserverActor<BattleAlly>();
        var enemy = ObserverActor<BattleEnemy>();
        var allies = battle.AllyTeam = FreezeFixture<BattleTeam>();
        allies.Chars = new List<BattleChar> { owner, peer };
        allies.DummyCharAlly = ObserverActor<BattleAlly>();
        allies.LucyAlly = ObserverActor<BattleAlly>();
        battle.EnemyTeam = FreezeFixture<EnemyTeam>();
        battle.EnemyTeam.Chars = new List<BattleChar> { enemy };
        var equip = FreezeFixture<Item_Equip>();
        equip.ItemScript = FreezeFixture<EquipBase>();
        peer.Info.Equip.Add(null);
        peer.Info.Equip.Add(equip);
        Assert(SkillPreviewSafety.SafeBattleEquipment(owner, battle), "Empty slots and ordinary gear are safe.");
        equip.ItemScript = FreezeFixture<EItem.NurseSword>();
        Assert(!SkillPreviewSafety.SafeBattleEquipment(owner, battle), "A different ally owns NurseSword.");
        peer.Info.Equip.Remove(equip);
        equip.ItemScript = null;
        equip.Curse = FreezeFixture<ObserverCurse>();
        foreach (var actor in new BattleChar[] { owner, peer, enemy, allies.DummyCharAlly, allies.LucyAlly })
        {
            actor.Info.Equip.Add(equip);
            Assert(!SkillPreviewSafety.SafeBattleEquipment(owner, battle), "Reject a curse listener anywhere in dispatch.");
            actor.Info.Equip.Remove(equip);
        }
        Assert(SkillPreviewSafety.SafeBattleEquipment(owner, battle), "Removing listeners restores preview eligibility.");
        peer.Info.Equip = null;
        Assert(!SkillPreviewSafety.SafeBattleEquipment(owner, battle), "An unreadable roster cannot certify safety.");
    }

    private static T ObserverBuff<T>() where T : Buff
    {
        var buff = FreezeFixture<T>();
        buff.StackInfo = new List<StackBuff> { new StackBuff { UseState = ObserverActor<BattleAlly>() } };
        return buff;
    }

    private static void Test_ObserverBuffItems()
    {
        var buff = ObserverBuff<Buff>();
        Assert(SkillPreviewSafety.SafeLiveBuff(buff, 1), "Null Itemviews skips inventory creation.");
        buff.Itemviews = new List<ItemBase>();
        Assert(SkillPreviewSafety.SafeLiveBuff(buff, 1), "Empty Itemviews is also safe.");
        var reward = FreezeFixture<Item_Equip>();
        reward.StackCount = 7;
        buff.Itemviews.Add(reward);
        Assert(!SkillPreviewSafety.SafeLiveBuff(buff, 1) && !reward._Isidentify && reward.StackCount == 7,
            "Never construct an inventory over the live reward list.");
        buff.Itemviews.Clear();
        buff.CautionView = true;
        Assert(!SkillPreviewSafety.SafeLiveBuff(buff, 1) && buff.CautionView, "Keep one-time warnings intact.");
    }

    private static void Test_ObserverBuffDescription()
    {
        foreach (var buff in new Buff[] { ObserverBuff<B_Joey_T_7>(), ObserverBuff<B_Leryn_8>(),
            ObserverBuff<B_ProgramMaster_1_Select_T>() })
            Assert(SkillPreviewSafety.SafeLiveBuff(buff, 179), "Inherited base description: " + buff.GetType().Name);
        var torch = ObserverBuff<B_TorchEffect>();
        Assert(!SkillPreviewSafety.SafeLiveBuff(torch, 1), "The torch override can store its target name in temp.");
        Assert(!SkillPreviewSafety.SafeLiveBuff(ObserverBuff<B_Joey_T_0>(), 1),
            "A reviewed temporary Init is not approval to run a live DescExtended.");
        var stacked = ObserverBuff<Buff>();
        var second = ObserverActor<BattleEnemy>();
        stacked.StackInfo.Add(new StackBuff { UseState = second });
        var last = typeof(Character).GetField("getstat_BeforeFrameCount", BindingFlags.NonPublic | BindingFlags.Instance);
        last.SetValue(stacked.StackInfo[0].UseState.Info, 1);
        Assert(SkillPreviewSafety.SafeLiveBuff(stacked, 179) && !SkillPreviewSafety.SafeLiveBuff(stacked, 180),
            "Base DescInit would refresh the second stack's stats at 180 frames.");
    }

    private sealed class ObserverItem : ItemBase
    {
        internal bool? known;
        internal bool nameRead;
        public override bool IsIdentify { get { return known.Value; } }
        public override string GetName { get { nameRead = true; return "Visible reward"; } }
    }

    private static RandomItemBtn ObserverButton(params ItemBase[] items)
    {
        var button = FreezeFixture<RandomItemBtn>();
        // The native InventoryItems setter refreshes the UI. Supply only its backing list.
        typeof(InventoryManager).GetField("_items", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(button, new List<ItemBase>(items));
        button.Name = FreezeFixture<TMPro.TextMeshProUGUI>();
        typeof(TMPro.TMP_Text).GetField("m_text", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(button.Name, "STALE_REWARD");
        return button;
    }

    private static void Test_ObserverUnboundItems()
    {
        var menu = new SelectItemStateDto();
        var failed = new ObserverItem { itemkey = "HIDDEN_KEY", known = null };
        WorldStateReader.ReadSelectItemOption(menu, ObserverButton(), 0, null);
        WorldStateReader.ReadSelectItemOption(menu, ObserverButton((ItemBase)null), 1, null);
        WorldStateReader.ReadSelectItemOption(menu, ObserverButton(failed), 2, null);
        var snap = new WorldSnapshotDto { selectItem = menu };
        WorldStateReader.PopulateSelectItemActions(snap);
        Assert(menu.items.Count == 3 && menu.itemInstances.Count == 0 && !failed.nameRead &&
            snap.decisionReadiness == "UNREADABLE_DECISION" && snap.unreadableDecisionReason == "SELECT_ITEM_OPTIONS_INCOMPLETE" &&
            snap.availableWorldActions.Count == 0, "No failed row may bind a selection.");
        for (int i = 0; i < menu.items.Count; i++)
        {
            var row = menu.items[i];
            Assert(row.index == i && !row.identified && !row.usable && row.key == null && row.name == "Unidentified Item" &&
                row.identificationStatus == "IDENTIFICATION_READ_FAILED", "Redact failed slot " + i);
        }
        var json = StateSerializer.SerializeObject(menu);
        Assert(!json.Contains("STALE_REWARD") && !json.Contains("HIDDEN_KEY"), "No residual label or key on the wire.");
    }

    private static void Test_ObserverBoundItems()
    {
        var menu = new SelectItemStateDto { canCancel = true };
        var known = new ObserverItem { itemkey = "visible", known = true };
        var hidden = new ObserverItem { itemkey = "HIDDEN_KEY", known = false };
        WorldStateReader.ReadSelectItemOption(menu, ObserverButton(known), 0, null);
        WorldStateReader.ReadSelectItemOption(menu, ObserverButton(hidden), 1, null);
        var snap = new WorldSnapshotDto { selectItem = menu };
        WorldStateReader.PopulateSelectItemActions(snap);
        Assert(menu.items[0].identified && menu.items[0].key == "visible" && menu.items[0].name == "Visible reward" &&
            menu.items[0].identificationStatus == "IDENTIFIED" && menu.itemInstances[0] == CampAnvilActions.Identity(known),
            "Read identified items through the instance.");
        Assert(!menu.items[1].identified && menu.items[1].identificationStatus == "UNIDENTIFIED" && !hidden.nameRead &&
            menu.items[1].key == null && menu.itemInstances[1] == CampAnvilActions.Identity(hidden),
            "A bound but unidentified item stays selectable without revealing its identity.");
        Assert(snap.decisionReadiness == "READY" && snap.availableWorldActions.Count == 3 &&
            snap.availableWorldActions[2].commandType == "world_cancel_ui", "Preserve both choices and cancel.");

        menu = new SelectItemStateDto();
        WorldStateReader.ReadSelectItemOption(menu, ObserverButton(), 0, null);
        WorldStateReader.ReadSelectItemOption(menu, ObserverButton(known), 1, null);
        snap = new WorldSnapshotDto { selectItem = menu };
        WorldStateReader.PopulateSelectItemActions(snap);
        var action = snap.availableWorldActions.Single();
        Assert(action.commandType == "world_select_item" && (int)action.payload["optionIndex"] == 1 &&
            !menu.itemInstances.ContainsKey(0), "A missing binding must not shift or impersonate its neighbor.");
    }

    // Exercise the compiled entry points that cannot run through Unity UI offline.
    private static void Test_CompiledObserverGuards()
    {
        using (var assembly = AssemblyDefinition.ReadAssembly(typeof(WorldStateReader).Assembly.Location))
        {
            var reader = assembly.MainModule.GetType(typeof(WorldStateReader).FullName);
            var meta = reader.Methods.Where(m => m.Name == "ReadRunMetaAndEconomy" || m.Name == "ReadSaveMeta")
                .SelectMany(m => m.Body.Instructions).ToList();
            Assert(meta.Any(i => i.OpCode == OpCodes.Ldfld && ((FieldReference)i.Operand).Name == "_NowData") &&
                !meta.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).DeclaringType.Name == "SaveManager") &&
                !meta.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).DeclaringType.Name == "NewSaveData"),
                "Snapshot reads the backing save without calling getters or storing to it.");
            var map = reader.Methods.Single(m => m.Name == "ReadOverworld").Body.Instructions;
            Assert(map.Any(i => i.OpCode == OpCodes.Ldfld && ((FieldReference)i.Operand).Name == "CanNextStage") &&
                !map.Any(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "get_ClearMap") &&
                !map.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "DoorOpen"),
                "Check the boss tile path as well as the initial map summary.");
            var safety = assembly.MainModule.GetType(typeof(SkillPreviewSafety).FullName);
            Assert(safety.Methods.Single(m => m.Name == "SafeBattleBuff").Body.Instructions.Any(i =>
                i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "SafeBattleEquipment"),
                "Check global equipment on the temporary buff path.");
            var preview = assembly.MainModule.GetType(typeof(PlayerTooltip).FullName).Methods.Single(m => m.Name == "PreviewBuff");
            var calls = preview.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().Select(m => m.Name).ToList();
            Assert(calls.Contains("SafeLiveBuff") && calls.IndexOf("SafeLiveBuff") < calls.IndexOf("OnPointerEnter"),
                "The live buff guard must run before the native hover.");
        }
    }
}
