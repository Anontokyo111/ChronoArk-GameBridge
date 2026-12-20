using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using ChronoArkGameBridge;
using GameDataEditor;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Terminal = ChronoArkGameBridge.BattleTerminalSettlement;

namespace ChronoArkGameBridge
{
    internal sealed partial class CommandExecutor
    {
        // Legacy ExecuteSwap fixtures provide synthetic, stable card numbers and no Unity
        // registry. Reconstruct their mock entities only in the offline test assembly.
        partial void ReadSimulatedExchange(CommandRequest request, GameStateSnapshot before,
            DecisionSnapshotDto snapshot, ref ExchangeChange change)
        {
            if (triggerOverride == null || registry != null || snapshot == null || snapshot.state == null ||
                snapshot.state.hand == null || before.hand == null) return;
            var cards = before.hand.ToDictionary(row => row.instanceId, row => new Skill());
            var prior = new HashSet<Skill>(cards.Values, BattleEntityRegistry.ReferenceEqualityComparer<Skill>.Instance);
            change = ReadExchangeHand(prior, cards[request.payload.cardInstanceId.Value],
                snapshot.state.hand.Select(row => cards.ContainsKey(row.instanceId) ? cards[row.instanceId] : new Skill()).ToList());
        }
    }
}

public static partial class CommandExecutorDynamicTests
{
    internal static class BattleAuditFixesTests
    {
        internal static void RunAll()
        {
            BattleReadOnlyPurityTests.RunAll();
            Run("BattleAudit_P107_ReadOnlyWindowIL", WindowIL);
            Run("BattleAudit_P107_ClosedFlagsPreserveWasteMode", WindowFlags);
            Run("BattleAudit_P203_CountDistinctUnityFrames", StableFrames);
            Run("BattleAudit_P101_NativeTargetFlowAndNoReroll", TargetIL);
            foreach (var scenario in new[] { "exact", "confusion", "random_enemy", "nestedRestore", "unrelatedQuery",
                "wrongTarget", "wrongSkill", "wrongCaster", "wrongAnchor", "differentList", "mutatedList",
                "differentBattle", "differentForce", "outsideUse", "nestedUse", "noEffect", "wrongCommand",
                "lateResolution", "noBoundary", "changedMaster", "randomAlly", "randomMultiple",
                "randomWithoutResolver", "randomOverride", "wrongResolverSkill", "enemy_PlusRandom", "plusPrimaryOnly" })
                Run("BattleAudit_P101_" + scenario, () => TargetExecution(scenario));

            foreach (var command in new[] { "play_card", "use_fixed_ability" })
                foreach (var scenario in new[] { "reward", "delayedReward", "stageBoss", "noWitness",
                    "noWin", "noReward", "stale", "otherSession", "otherBattle", "exitBeforeReward" })
                    Run("BattleAudit_P102_" + command + "_" + scenario, () => TerminalPoll(command, scenario));

            foreach (var scenario in new[] { "closedDelay", "queued", "quiet", "deadline", "unproven", "blocked",
                "unknown", "otherSession", "incomplete" })
                Run("BattleAudit_P104_" + scenario, () => ModalGap(scenario));

            Run("BattleAudit_FieldNativeOrder", FieldNativeOrder);
            foreach (var command in new[] { "wait_turn", "play_card", "use_fixed_ability" })
                foreach (var scenario in new[] { "direct", "pending", "noWitness", "noWin", "noEnd" })
                    Run("BattleAudit_Field_" + command + "_" + scenario, () => StageField(command, scenario));
            foreach (var scenario in new[] { "foreignEnd", "defeat", "lateWitness", "wrongWitness", "nonBoss",
                "alreadyClear", "otherBattle", "otherSession", "stale", "otherRun", "otherSlot", "otherField",
                "otherStage", "otherStageData", "bossReset", "newGeneration", "newBattle", "callback", "reward",
                "otherRequest", "changedId", "payload" })
                Run("BattleAudit_FieldReject_" + scenario, () => StageField("play_card", scenario));
            foreach (var scenario in new[] { "mask", "reveal", "targetRemains", "newDraw", "maskedDraw",
                "discardOnly", "otherBattle", "newGeneration", "missingBinding" })
                Run("BattleAudit_Exchange_" + scenario, () => Exchange(scenario));
            Run("BattleAudit_FixedButtonGap", FixedButtonGap);
        }

        private static T LiveStub<T>() where T : UnityEngine.Object
        {
            var stub = Blank<T>();
            typeof(UnityEngine.Object).GetField("m_CachedPtr", BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(stub, new IntPtr(1));
            return stub;
        }

        private static bool Calls(MethodDefinition method, string owner, string name)
        {
            return method.Body.Instructions.Any(i => i.Operand is MethodReference &&
                ((MethodReference)i.Operand).DeclaringType.Name == owner && ((MethodReference)i.Operand).Name == name);
        }

        private static void WindowIL()
        {
            using (var native = AssemblyDefinition.ReadAssembly(typeof(BattleSystem).Assembly.Location))
            using (var bridge = AssemblyDefinition.ReadAssembly(typeof(BattleActionGate).Assembly.Location))
            {
                var getter = native.MainModule.GetType("BattleActWindow").Methods.Single(m => m.Name == "get_On");
                var quit = native.MainModule.GetType("TrashButton").Methods.Single(m => m.Name == "Quit");
                Assert(Calls(getter, "TrashButton", "Quit") && Calls(getter, "Animator", "SetTrigger") &&
                    quit.Body.Instructions.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "WasteMode"),
                    "shipped getter can change discard state");
                foreach (var field in new[] { "instance", "EnemyCheck", "BattleEndBool", "TurnEndFlag", "_On" })
                    Assert(getter.Body.Instructions.Any(i => i.Operand is FieldReference &&
                        ((FieldReference)i.Operand).Name == field), "getter field " + field);

                foreach (var reader in new[] { typeof(GameStateReader), typeof(BattleActionGate), typeof(HandPresentation) })
                {
                    var methods = bridge.MainModule.GetType(reader.FullName).Methods.Where(m => m.HasBody).ToList();
                    Assert(methods.Any(m => Calls(m, "BattleActionGate", "ReadActionWindow")), reader.Name + " uses field reader");
                    Assert(!methods.Any(m => Calls(m, "BattleActWindow", "get_On") || Calls(m, "TrashButton", "Quit") ||
                        Calls(m, "Animator", "SetTrigger") || Calls(m, "Animator", "ResetTrigger") ||
                        m.Body.Instructions.Any(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "WasteMode")),
                        reader.Name + " must not drive UI or discard");
                }
            }
        }

        private static void WindowFlags()
        {
            var previous = BattleSystem.instance;
            try
            {
                var battle = BattleSystem.instance = LiveStub<BattleSystem>();
                Assert(!BattleActionGate.ReadActionWindow(battle).HasValue, "no window");
                var window = battle.ActWindow = LiveStub<BattleActWindow>();
                var on = typeof(BattleActWindow).GetField("_On", BindingFlags.NonPublic | BindingFlags.Instance);
                for (int flags = 0; flags < 16; flags++)
                {
                    battle.WasteMode = true;
                    on.SetValue(window, (flags & 1) != 0);
                    battle.EnemyCheck = (flags & 2) != 0;
                    battle.BattleEndBool = (flags & 4) != 0;
                    window.TurnEndFlag = (flags & 8) != 0;
                    Assert(BattleActionGate.ReadActionWindow(battle) == (flags == 1) && battle.WasteMode,
                        "window truth table and unchanged WasteMode, flags " + flags);
                }
                battle.EnemyCheck = battle.BattleEndBool = window.TurnEndFlag = false;
                BattleSystem.instance = null;
                Assert(BattleActionGate.ReadActionWindow(battle) == false, "missing native singleton");
                BattleSystem.instance = LiveStub<BattleSystem>();
                Assert(BattleActionGate.ReadActionWindow(battle) == false, "stale battle");
            }
            finally { BattleSystem.instance = previous; }
        }

        private static void StableFrames()
        {
            int frame = 0;
            var gate = new BattleActionGate(() => frame);
            for (int i = 0; i < 12; i++)
                Assert(gate.SampleStability("a", 1 + i * 0.01f).stableFrames == 1, "same Unity frame");
            frame = 7;
            var next = gate.SampleStability("a", 1.25f);
            Assert(next.stableFrames == 2 && next.stableMs == 250, "count only sampled frames, preserve realtime");
            Assert(gate.SampleStability("b", 1.5f).stableFrames == 1 &&
                gate.SampleStability("b", 1.5f).stableMs == 0, "hash change within a frame");
            frame++;
            Assert(gate.SampleStability("b", 2f).stableFrames == 2, "next frame");
            gate.ResetStability();
            Assert(gate.SampleStability("b", 2f).stableFrames == 1, "command reset");
            gate.SampleStability(null, 2f);
            frame++;
            Assert(gate.SampleStability(null, 3f).stableFrames == 1, "missing hash never stabilizes");
        }

        private static void TargetIL()
        {
            using (var native = AssemblyDefinition.ReadAssembly(typeof(BattleSystem).Assembly.Location))
            using (var bridge = AssemblyDefinition.ReadAssembly(typeof(Terminal).Assembly.Location))
            {
                var battle = native.MainModule.GetType("BattleSystem");
                var add = battle.Methods.Single(m => m.Name == "SkillTargetAdd" && m.Parameters.Count == 1 &&
                    m.Parameters[0].ParameterType.Name == "BattleChar");
                var resolve = battle.Methods.Single(m => m.Name == "SkillTargetReturn" && m.Parameters.Count == 3);
                Assert(Calls(add, "BattleSystem", "SkillTargetReturn") && Calls(add, "BattleChar", "UseSkill") &&
                    Calls(resolve, "RandomManager", "Random") && resolve.Body.Instructions.Any(i =>
                        i.Operand is FieldReference && ((FieldReference)i.Operand).Name == "s_targettype_random_enemy"),
                    "native selection resolves random enemies before dispatch");
                var use = native.MainModule.GetType("BattleAlly").Methods.Single(m => m.Name == "UseSkill" &&
                    m.Parameters[1].ParameterType.FullName.Contains("<BattleChar>"));
                var il = use.Body.Instructions;
                var predicate = ((MethodReference)il.Single(i => i.OpCode == OpCodes.Ldftn).Operand).Resolve();
                var replace = il.Single(i => i.OpCode == OpCodes.Starg_S || i.OpCode == OpCodes.Starg);
                var finish = il.Single(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "UseSkillAfter");
                var execute = il.Single(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "UseSkill");
                Assert(predicate.Body.Instructions.Any(i => i.OpCode == OpCodes.Isinst &&
                    ((TypeReference)i.Operand).FullName == "Curse.Curse_confusion") &&
                    Calls(use, "RandomManager", "RandomPer") && Calls(use, "BattleSystem", "IsSelect") &&
                    ((ParameterDefinition)replace.Operand).Index == 1 && ((MethodReference)replace.Previous.Operand).FullName == resolve.FullName &&
                    replace.Offset < finish.Offset && finish.Offset < execute.Offset && execute.Previous.OpCode == OpCodes.Ldarg_2 &&
                    Calls(use, "BattleChar", "UseSkill"), "only confusion replaces Target before UseSkillAfter and dispatch");
                var methods = bridge.MainModule.GetType(typeof(Terminal).FullName).Methods
                    .Concat(bridge.MainModule.GetType(typeof(CommandExecutor).FullName).Methods)
                    .Where(m => m.HasBody && new[] { "ResolvedTargets", "EnterAllyUse", "LeaveAllyUse", "UsedSkill",
                        "FinishTargetSelection", "BoundActorSkill", "IsResolvedSingleTarget", "MatchesPrimaryTarget" }.Contains(m.Name));
                foreach (var m in methods)
                    Assert(!m.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().Any(call =>
                        call.DeclaringType.Name.Contains("Random") || call.Name == "SkillTargetReturn" || call.Name == "IsSelect"),
                        "no selection or RNG replay in " + m.Name);
            }
        }

        private const BindingFlags Hidden = BindingFlags.Static | BindingFlags.NonPublic;

        // Invoke the registered callbacks on managed stubs. No native resolver, game
        // method, save IO or Harmony patch installation is needed for this replay.
        private static void Observe(string callback, params object[] args)
        {
            typeof(Terminal).GetMethod(callback, Hidden).Invoke(null, args);
        }

        private static void WithinUse(BattleAlly caster, Skill skill, List<BattleChar> input, Action action)
        {
            var args = new object[] { caster, skill, input, null };
            Observe("EnterAllyUse", args);
            try { action(); }
            finally { Observe("LeaveAllyUse", args[3]); }
        }

        private static void TargetExecution(string scenario)
        {
            var installed = typeof(Terminal).GetField("installed", Hidden);
            var wasInstalled = installed.GetValue(null);
            var previous = BattleSystem.instance;
            var previousManager = SaveManager.savemanager;
            try
            {
                installed.SetValue(null, true);
                var manager = SaveManager.savemanager = LiveStub<SaveManager>();
                manager._NowData = Blank<NewSaveData>();
                manager._NowSaveSlot = Blank<SaveSlotData>();
                var battle = BattleSystem.instance = LiveStub<BattleSystem>();
                var caster = battle.ActionAlly = LiveStub<BattleAlly>();
                caster.BattleInfo = battle;
                var a = LiveStub<BattleEnemy>();
                BattleChar b = scenario == "randomAlly" ? (BattleChar)LiveStub<BattleAlly>() : LiveStub<BattleEnemy>();
                a.BattleInfo = battle;
                b.BattleInfo = scenario == "differentBattle" ? LiveStub<BattleSystem>() : battle;
                var registry = new BattleEntityRegistry();
                var req = PlayReq("target-proof", 1);
                req.payload.targetActorId = registry.GetOrAssignActorId(a, true);
                var before = MakeSnap(100, "h100", true, "READY", new List<int> { 1 });
                var after = MakeSnap(101, "h101", true, "READY", new List<int>());
                bool random = scenario.StartsWith("random", StringComparison.Ordinal);
                string type = random ? "random_enemy" : scenario == "enemy_PlusRandom" || scenario == "plusPrimaryOnly"
                    ? "enemy_PlusRandom" : "enemy";
                var data = Blank<GDESkillData>();
                var targetType = Blank<GDEs_targettypeData>();
                const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(GDEs_targettypeData).GetField("_key", fields).SetValue(targetType,
                    scenario == "randomOverride" ? "enemy" : type);
                typeof(GDESkillData).GetField("_Target", fields).SetValue(data, targetType);
                var card = battle.SelectedSkill = new Skill { Master = caster, MySkill = data };
                if (scenario == "randomOverride") card.AllExtendeds.Add(new Skill_Extended { ChangedTarget = type });
                var initial = new List<BattleChar> { random ? b : a };
                if (scenario == "randomMultiple") initial.Add(a);
                var actual = random || scenario == "exact" ? initial : new List<BattleChar> { b };
                if (scenario == "enemy_PlusRandom") actual.Add(a);

                Terminal.Begin(req, before.state, battle, registry);
                Terminal.BindSkill(card, a, type);
                Action effect = () => Observe("UsedSkill", scenario == "wrongCaster" ? LiveStub<BattleAlly>() : card.Master,
                    scenario == "wrongSkill" ? new Skill { Master = caster, MySkill = data } : card,
                    scenario == "differentList" ? new List<BattleChar>(actual) : actual);
                Terminal.Invoke(() =>
                {
                    if (scenario != "randomWithoutResolver")
                        Observe("ResolvedTargets", battle, card, scenario == "wrongAnchor" ? b : a, null, initial);
                    WithinUse(caster, card, initial, () =>
                    {
                        if (!random && scenario != "exact" && scenario != "wrongTarget" && scenario != "lateResolution")
                            Observe("ResolvedTargets", battle, scenario == "wrongResolverSkill" ?
                                new Skill { Master = caster, MySkill = data } : card, b, null, actual);
                        if (scenario != "noBoundary") Observe("FinishTargetSelection", caster, card);
                        if (scenario == "lateResolution") Observe("ResolvedTargets", battle, card, b, null, actual);
                        if (scenario == "unrelatedQuery") Observe("ResolvedTargets", battle, card, a, null, initial);
                        if (scenario == "changedMaster") card.Master = LiveStub<BattleAlly>();
                        if (scenario == "mutatedList") actual[0] = LiveStub<BattleEnemy>();
                        if (scenario == "nestedUse" || scenario == "nestedRestore")
                        {
                            WithinUse(caster, card, initial, () => { if (scenario == "nestedUse") effect(); });
                            if (scenario == "nestedUse") return;
                        }
                        if (scenario == "differentForce")
                        {
                            var force = new object[] { new object(), null };
                            Observe("EnterForce", force);
                            try { effect(); }
                            finally { Observe("LeaveForce", force[1]); }
                            return;
                        }
                        if (scenario != "outsideUse" && scenario != "noEffect") effect();
                    });
                    if (scenario == "outsideUse") effect();
                    return true;
                });
                if (scenario == "wrongCommand") req.payload.cardInstanceId = 2;
                var progress = Terminal.ReadScriptedProgress(req, before.state, after);
                bool witnessed = progress != null && progress.ActionWitness == "BOUND_SKILL_USED";
                bool success = scenario == "exact" || scenario == "confusion" || scenario == "random_enemy" ||
                    scenario == "nestedRestore" || scenario == "unrelatedQuery";
                var observed = CommandExecutor.CheckEffectObserved(true, req, before.state, after.state, witnessed);
                Assert(witnessed == success && (success ? observed.Kind == EffectObservationKind.Confirmed :
                    observed.IndeterminateReason == "PLAY_CARD_EXECUTION_UNVERIFIED"), "bound target " + scenario);
                if (success)
                {
                    Assert(!progress.NativeVictory, "execution does not imply a win");
                    // Simulate the WinCheck marker on this exact lease without invoking the game.
                    var lease = typeof(Terminal).GetField("active", Hidden).GetValue(null);
                    lease.GetType().GetField("won", fields).SetValue(lease, true);
                    Assert(Terminal.ReadScriptedProgress(req, before.state, after).NativeVictory, "forward the bound win");
                    var stillInHand = MakeSnap(102, "unrelated-drift", true, "READY", new List<int> { 1 });
                    Assert(CommandExecutor.CheckEffectObserved(true, req, before.state, stillInHand.state, witnessed)
                        .Kind == EffectObservationKind.Indeterminate, "witness cannot replace ordinary hand removal");
                }
            }
            finally
            {
                Terminal.Cancel();
                installed.SetValue(null, wasInstalled);
                BattleSystem.instance = previous;
                SaveManager.savemanager = previousManager;
            }
        }

        private static CommandResultDto Settle(CommandRequest request, DecisionSnapshotDto before,
            Func<int, DecisionSnapshotDto> poll, Terminal.ScriptedBattleProgress progress, bool closed, out int code,
            BattleEntityRegistry registry = null, Action<CommandExecutor, CommandExecutor.TriggerOutcome> bind = null)
        {
            int polls = 0;
            var dispatcher = new MainThreadDispatcher();
            using (var stop = new ManualResetEventSlim())
            {
                var thread = new Thread(() => { while (!stop.IsSet) { dispatcher.Drain(); Thread.Sleep(1); } });
                thread.Start();
                try
                {
                    CommandExecutor executor = null;
                    executor = new CommandExecutor(dispatcher, registry, null, null, new CommandHistoryStore(null),
                        (ms, frames) => poll(++polls), null, (req, play, ms, frames, tracker) =>
                        {
                            tracker.SetStage(ExecutionStage.Triggered);
                            var trigger = CommandExecutor.TriggerOutcome.Success(before);
                            if (bind != null) bind(executor, trigger);
                            if (request.commandType == "select_modal_skill") trigger.selectedWindowClosed = () => closed;
                            return trigger;
                        }, 1000, 5, scriptedProgressOverride: (req, origin, latest) =>
                            progress ?? Terminal.ReadScriptedProgress(req, origin, latest));
                    return executor.Execute(request, CancellationToken.None, out code);
                }
                finally { stop.Set(); thread.Join(); }
            }
        }

        private static void FieldNativeOrder()
        {
            using (var native = AssemblyDefinition.ReadAssembly(typeof(BattleSystem).Assembly.Location))
            {
                var battle = native.MainModule.GetType("BattleSystem");
                var clear = battle.NestedTypes.Single(t => t.Name.StartsWith("<ClearBattle>"))
                    .Methods.Single(m => m.Name == "MoveNext").Body.Instructions;
                var boss = clear.Single(i => i.OpCode == OpCodes.Stfld && ((FieldReference)i.Operand).Name == "BossClear");
                var end = clear.Single(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "BattleEnd");
                Assert(boss.Offset < end.Offset && boss.Previous.OpCode == OpCodes.Ldc_I4_1 &&
                    end.Previous.OpCode == OpCodes.Ldc_I4_0 &&
                    Calls(battle.Methods.Single(m => m.Name == "BattleEnd"), "FieldSystem", "BattleEnd"),
                    "the native boss clear precedes the non-defeat BattleEnd postfix");
                var unload = native.MainModule.GetType("FieldSystem").NestedTypes.Single(t => t.Name.StartsWith("<BattleEnd>"))
                    .Methods.Single(m => m.Name == "MoveNext").Body.Instructions;
                var wait = unload.First(i => i.Operand is MethodReference && ((MethodReference)i.Operand).Name == "UnloadSceneAsync");
                var release = unload.Single(i => i.OpCode == OpCodes.Stsfld &&
                    ((FieldReference)i.Operand).FullName == "BattleSystem BattleSystem::instance");
                var callback = unload.First(i => i.OpCode == OpCodes.Stfld &&
                    ((FieldReference)i.Operand).Name == "BattleAfterDelegate");
                Assert(wait.Offset < release.Offset && release.Offset < callback.Offset,
                    "field handoff must outlive the singleton and wait for the delegate");
            }
        }

        private static void StageField(string command, string scenario)
        {
            var installed = typeof(Terminal).GetField("installed", Hidden);
            var wasInstalled = installed.GetValue(null);
            var oldBattle = BattleSystem.instance;
            var oldField = FieldSystem.instance;
            var oldStage = StageSystem.instance;
            var oldManager = SaveManager.savemanager;
            var oldRun = PlayData.TSavedata;
            try
            {
                installed.SetValue(null, true);
                var manager = SaveManager.savemanager = LiveStub<SaveManager>();
                manager._NowData = Blank<NewSaveData>();
                manager._NowSaveSlot = Blank<SaveSlotData>();
                var run = PlayData.TSavedata = Blank<TempSaveData>();
                run.BossClear = scenario == "alreadyClear";
                var field = FieldSystem.instance = LiveStub<FieldSystem>();
                var stage = StageSystem.instance = LiveStub<StageSystem>();
                stage.StageData = Blank<GDEStageData>();
                const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(GDEStageData).GetField("_key", fields).SetValue(stage.StageData, GDEItemKeys.Stage_Stage1_1);
                var battle = BattleSystem.instance = LiveStub<BattleSystem>();
                battle.BossBattle = scenario != "nonBoss";
                var registry = new BattleEntityRegistry();
                var before = MakeSnap(100, "h100", true, "READY", new List<int> { 1 });
                var req = PlayReq("field-proof", 1, 160);
                req.commandType = command;
                if (command == "wait_turn") req.payload = null;
                if (command == "use_fixed_ability")
                {
                    req.payload = new CommandPayload { actorId = "ally_1" };
                    before.state.allies.Add(new ActorDto { id = "ally_1", fixedAbility = new FixedAbilityDto { skillKey = "strike" } });
                }
                Terminal.Begin(req, before.state, battle, registry);
                // Stand in for the stack-checked EnemyTurn/WinCheck callbacks. Exercise the
                // real lease, skill observer, BattleEnd postfix, field read and polling loop.
                var lease = typeof(Terminal).GetField("active", Hidden).GetValue(null);
                var accepted = lease.GetType().GetField("accepted", fields);
                if (scenario != "noWitness" && scenario != "lateWitness")
                {
                    if (command == "wait_turn" || scenario == "wrongWitness") accepted.SetValue(lease, "WAIT_TURN_USED");
                    else
                    {
                        var skill = new Skill { Master = LiveStub<BattleAlly>() };
                        Terminal.BindSkill(skill);
                        Terminal.Invoke(() => { Observe("UsedSkill", skill.Master, skill, null); return true; });
                    }
                }
                lease.GetType().GetField("won", fields).SetValue(lease, scenario != "noWin");
                run.BossClear = true;
                if (scenario != "noEnd")
                    Observe("ScriptedBattleEnd", scenario == "foreignEnd" ? LiveStub<BattleSystem>() : battle, scenario == "defeat");
                if (scenario == "lateWitness") accepted.SetValue(lease, "BOUND_SKILL_USED");
                BattleSystem.instance = scenario == "newBattle" ? LiveStub<BattleSystem>() : null;
                if (scenario == "otherRun") PlayData.TSavedata = Blank<TempSaveData>();
                if (scenario == "otherSlot") manager._NowSaveSlot = Blank<SaveSlotData>();
                if (scenario == "otherField") FieldSystem.instance = LiveStub<FieldSystem>();
                if (scenario == "otherStage") StageSystem.instance = LiveStub<StageSystem>();
                if (scenario == "otherStageData")
                {
                    stage.StageData = Blank<GDEStageData>();
                    typeof(GDEStageData).GetField("_key", fields).SetValue(stage.StageData, GDEItemKeys.Stage_Stage1_1);
                }
                if (scenario == "bossReset") run.BossClear = false;
                if (scenario == "newGeneration") registry.Reset();
                if (scenario == "callback") field.BattleAfterDelegate = () => { throw new Exception("invoked"); };
                if (scenario == "otherRequest") req = PlayReq("field-proof", 1, 160);
                if (scenario == "changedId") req.commandId = "foreign";
                if (scenario == "payload") req.payload.cardInstanceId = 2;
                int code;
                var result = Settle(req, before, poll =>
                {
                    var after = MakeSnap(scenario == "stale" ? 100 : 100 + poll, "end", false, "BATTLE_ENDED",
                        null, nullHand: true, status: "outside", inBattle: false, battleEnded: true, turn: null);
                    if (scenario == "otherBattle") after.state.battleId = "b2";
                    if (scenario == "otherSession") after.state.sessionId = "other";
                    if (scenario == "pending" && poll == 1) after.state.stageBossVictoryPending = true;
                    else if (scenario == "reward") after.state.victoryRewardReady = true;
                    else after.state.stageBossVictorySurface = "field";
                    return after;
                }, null, false, out code);
                if (scenario == "direct" || scenario == "pending")
                    Assert(code == 200 && result.ok && result.verification.effectObserved &&
                        result.verification.evidenceType == "STAGE_BOSS_VICTORY_HANDOFF" &&
                        result.verification.diffSummary.Contains(command == "wait_turn" ? "WAIT_TURN_USED" : "BOUND_SKILL_USED") &&
                        result.snapshot.state.sequence == (scenario == "pending" ? 102 : 101), command + " " + scenario + " " + result.errorCode);
                else Assert(code == 504 && result.status == CommandStatus.OutcomeUnknown &&
                    !result.verification.effectObserved, command + " rejected " + scenario + " " + result.errorCode);
            }
            finally
            {
                Terminal.Cancel();
                installed.SetValue(null, wasInstalled);
                BattleSystem.instance = oldBattle;
                FieldSystem.instance = oldField;
                StageSystem.instance = oldStage;
                SaveManager.savemanager = oldManager;
                PlayData.TSavedata = oldRun;
            }
        }

        private static void Exchange(string scenario)
        {
            var previous = BattleSystem.instance;
            try
            {
                var battle = BattleSystem.instance = LiveStub<BattleSystem>();
                var team = battle.AllyTeam = Blank<BattleTeam>();
                var target = new Skill();
                var retained = new Skill();
                team.Skills = new List<Skill> { target, retained };
                var registry = new BattleEntityRegistry();
                bool maskedTarget = scenario == "targetRemains" || scenario == "maskedDraw";
                int id = registry.HandId(target, maskedTarget);
                int otherId = registry.HandId(retained, scenario == "reveal");
                var before = SwapBaseline(scenario == "discardOnly");
                before.state.hand[0].instanceId = before.state.swapCandidates[0].cardInstanceId = id;
                before.state.hand[0].masked = maskedTarget;
                before.state.hand[1].instanceId = otherId;
                before.state.hand[1].masked = scenario == "reveal";
                if (maskedTarget) before.state.swapCandidates[0].discardOnly = null;
                var req = PlayReq("exchange-proof", id, 180);
                req.commandType = "exchange_card";
                bool draw = scenario != "mask" && scenario != "reveal" && scenario != "discardOnly";
                int code;
                var result = Settle(req, before, poll =>
                {
                    team.Skills.Clear();
                    team.Skills.Add(retained);
                    if (scenario == "targetRemains") team.Skills.Add(target);
                    if (draw) team.Skills.Add(new Skill());
                    registry.RetireAbsentMasks(team.Skills);
                    var after = SwapResult(1);
                    foreach (var skill in team.Skills)
                    {
                        bool masked = ReferenceEquals(retained, skill) ? scenario != "reveal" : scenario == "maskedDraw";
                        after.state.hand.Add(new HandCardDto { masked = masked, instanceId = registry.HandId(skill, masked) });
                    }
                    after.state.stateHash = GameStateReader.ComputeStateHash(after.state);
                    if (scenario == "otherBattle") BattleSystem.instance = LiveStub<BattleSystem>();
                    if (scenario == "newGeneration") registry.Reset();
                    return after;
                }, null, false, out code, registry, (executor, trigger) =>
                {
                    if (scenario != "missingBinding") executor.BindExchangeHand(trigger, battle, target);
                });
                if (scenario == "newDraw" || scenario == "maskedDraw" || scenario == "discardOnly")
                {
                    var state = result.snapshot.state;
                    Assert(code == 200 && result.ok && result.verification.evidenceType == "EXCHANGE_CARD_VERIFIED" &&
                        result.verification.diffSummary.Contains("replacementObserved=" + draw) &&
                        state.hand[0].masked && state.hand[0].instanceId != otherId &&
                        state.stateHash == GameStateReader.ComputeStateHash(state), "native evidence and anonymous snapshot " + scenario);
                    if (maskedTarget) Assert(!result.verification.diffSummary.Contains("discardOnly") &&
                        state.hand[1].masked, "masked draw cannot reveal the hidden discard branch");
                }
                else Assert(code == 504 && result.status == CommandStatus.OutcomeUnknown && !result.verification.effectObserved,
                    "exchange not proven by " + scenario + " " + result.errorCode);
            }
            finally { BattleSystem.instance = previous; }
        }

        private static void FixedButtonGap()
        {
            var req = PlayReq("fixed-gap", 1, 180);
            req.commandType = "use_fixed_ability";
            req.payload = new CommandPayload { actorId = "ally_1" };
            var before = MakeSnap(100, "h100", true, "READY", null);
            var after = MakeSnap(101, "gap", true, "READY", null);
            before.state.allies.Add(new ActorDto { id = "ally_1",
                fixedAbility = new FixedAbilityDto { skillKey = "strike", name = "Strike" } });
            after.state.allies.Add(new ActorDto { id = "ally_1" });
            int code;
            var proof = new Terminal.ScriptedBattleProgress { ActionWitness = "BOUND_SKILL_USED" };
            var observed = Settle(req, before, n => after, proof, false, out code);
            Assert(code == 200 && observed.ok && observed.verification.evidenceType == "FIXED_ABILITY_USED" &&
                observed.verification.diffSummary.Contains("BOUND_SKILL_USED") &&
                observed.snapshot.state.allies[0].fixedAbility == null, "preserve proof without inventing a button");
            var missing = Settle(req, before, n => after, null, false, out code);
            Assert(code == 504 && !missing.verification.effectObserved &&
                CommandExecutor.CheckFixedAbilityObserved(req, before.state, after.state).IndeterminateReason ==
                    "FIXED_ABILITY_DATA_MISSING", "a missing button alone is not execution");
            Action<string> reject = reason => Assert(CommandExecutor.CheckFixedAbilityObserved(req, before.state,
                after.state, true).Kind == EffectObservationKind.Indeterminate, reason);
            after.state.sequence = 100;
            reject("stale");
            after.state.sequence = 101;
            after.state.battleId = "b2";
            reject("different battle");
            after.state.battleId = "b1";
            req.commandType = "play_card";
            reject("wrong command");
            req.commandType = "use_fixed_ability";
            req.payload.actorId = "ally_2";
            reject("different caster");
            req.payload.actorId = "ally_1";
            before.state.allies[0].fixedAbility = null;
            reject("missing pre-use identity");
        }

        private static void TerminalPoll(string command, string scenario)
        {
            var before = MakeSnap(100, "h100", true, "READY", new List<int> { 1 });
            var req = PlayReq("terminal-" + scenario, 1, 200);
            if (command == "use_fixed_ability")
            {
                req.commandType = command;
                req.payload = new CommandPayload { actorId = "ally_1" };
                before.state.allies.Add(new ActorDto { id = "ally_1", fixedAbility = new FixedAbilityDto { name = "Strike" } });
            }
            var progress = new Terminal.ScriptedBattleProgress
            {
                ActionWitness = scenario == "noWitness" ? null : "BOUND_SKILL_USED",
                NativeVictory = scenario != "noWin"
            };
            int code;
            var result = Settle(req, before, poll =>
            {
                var snap = MakeSnap(scenario == "stale" ? 100 : 100 + poll, "end", false, "BATTLE_ENDED", null,
                    nullHand: true, status: "ended", inBattle: false, battleEnded: true, turn: null);
                if (scenario == "otherSession") snap.state.sessionId = "other";
                if (scenario == "otherBattle") snap.state.battleId = "b2";
                if (scenario == "exitBeforeReward" && poll > 1) snap.state.battleId = null;
                if (scenario == "stageBoss") snap.state.stageBossVictorySurface = "dialogue";
                else if (scenario != "noReward" && scenario != "exitBeforeReward" &&
                    (scenario != "delayedReward" || poll > 1)) GameStateReader.MarkBoundReward(snap.state, false);
                return snap;
            }, progress, false, out code);

            if (scenario == "reward" || scenario == "delayedReward" || scenario == "stageBoss")
            {
                string evidence = scenario == "stageBoss" ? "STAGE_BOSS_VICTORY_HANDOFF" :
                    command == "play_card" ? "PLAY_CARD_VICTORY_REWARD_READY" : "FIXED_ABILITY_USED";
                Assert(code == 200 && result.status == CommandStatus.Succeeded && result.verification.effectObserved &&
                    result.verification.evidenceType == evidence && result.verification.diffSummary.Contains("BOUND_SKILL_USED") &&
                    result.snapshot.state.sequence == (scenario == "delayedReward" ? 102 : 101), command + " " + scenario);
            }
            else Assert(code == 504 && result.status == CommandStatus.OutcomeUnknown && !result.verification.effectObserved &&
                result.errorCode == (scenario == "otherBattle" ? "BATTLE_SWITCHED_DURING_SETTLE" :
                    "BATTLE_ENDED_BEFORE_CONFIRMATION"), "unproven terminal " + scenario + " " + result.errorCode);
        }

        private static void ModalGap(string scenario)
        {
            var before = WithTurnModal(MakeSnap(100, "h100", false, BattleActionGate.SkillModalReason, null),
                "SelectSkillList", BattleActionGate.SkillModalReason, "opt_1");
            var req = new CommandRequest
            {
                protocolVersion = 1, commandId = "gap-" + scenario, commandType = "select_modal_skill",
                expectedBattleId = "b1", expectedStateHash = "h100", timeoutMs = 200,
                payload = new CommandPayload { modalSessionId = before.modalSelection.modalSessionId,
                    modalRevision = 1, modalOptionId = "opt_1" }
            };
            int code;
            var result = Settle(req, before, poll =>
            {
                var snap = MakeSnap(100 + poll, "gap", false, "ACTION_WINDOW_CLOSED", null);
                var gate = snap.actionReadiness;
                gate.actionWindow = false;
                gate.delayWait = scenario != "queued" && scenario != "quiet";
                gate.pendingDelayCount = scenario == "queued" ? 1 : 0;
                if (scenario == "blocked") gate.blockingUiOpen = true;
                if (scenario == "unknown") gate.modalState = "UNKNOWN";
                if (poll > 1 && (scenario == "closedDelay" || scenario == "queued" || scenario == "incomplete" ||
                    scenario == "otherSession"))
                {
                    WithTurnModal(snap, "SelectSkillList", BattleActionGate.SkillModalReason, "opt_2");
                    snap.modalSelection.modalSessionId = "page_2";
                    snap.modalSelection.optionsComplete = scenario != "incomplete";
                    if (scenario == "otherSession") snap.state.sessionId = "other";
                }
                return snap;
            }, null, scenario != "unproven", out code);

            if (scenario == "closedDelay" || scenario == "queued")
                Assert(code == 200 && result.status == CommandStatus.SucceededAwaitingModalChoice &&
                    result.snapshot.modalSelection.modalSessionId == "page_2" && result.snapshot.state.sequence == 102,
                    "return the actionable successor");
            else if (scenario == "quiet" || scenario == "deadline")
                Assert(code == 200 && result.status == CommandStatus.Succeeded &&
                    (scenario == "quiet" ? result.snapshot.state.sequence == 101 :
                        result.snapshot.state.sequence > 101 && result.verification.diffSummary.Contains("inputWindow=closed")),
                    "ordinary closure or proven closure at deadline");
            else Assert(code == 504 && result.status == CommandStatus.OutcomeUnknown && !result.verification.effectObserved,
                "no confirmed closure for " + scenario + " " + result.errorCode);
        }
    }
}
