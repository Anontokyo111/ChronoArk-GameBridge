using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using ChronoArkGameBridge;
using UnityEngine;
using OverworldInputMode = ChronoArkGameBridge.WorldActionExecutor.OverworldInputMode;

public static partial class CommandExecutorDynamicTests
{
    private static T Blank<T>() where T : class
    {
        return (T)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(T));
    }

    private static void NativeWaitAndRefusalIL()
    {
        using (var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(typeof(BattleSystem).Assembly.Location))
        {
            var module = assembly.MainModule;
            var button = module.GetType("WaitButton");
            var wait = button.Methods.Single(m => m.Name == "WaitAct").Body.Instructions;
            Func<Mono.Cecil.Cil.Instruction, string> name = i =>
                i.Operand is Mono.Cecil.MemberReference ? ((Mono.Cecil.MemberReference)i.Operand).Name : "";
            var turns = wait.Where(i => name(i) == "EnemyTurn").ToArray();
            Assert(turns.Length == 2 && turns.All(i => i.Previous.OpCode == Mono.Cecil.Cil.OpCodes.Ldc_I4_0),
                "both native waits enter EnemyTurn(false)");
            var counters = wait.Where(i => name(i) == "TurnUseWaitNum" && i.OpCode == Mono.Cecil.Cil.OpCodes.Stfld).ToArray();
            Assert(counters.Length == 2 && counters[0].Offset < turns[0].Offset &&
                turns[0].Offset < wait.Single(i => name(i) == "set_AP").Offset &&
                wait.Single(i => name(i) == "set_AP").Offset < counters[1].Offset &&
                counters[1].Offset < turns[1].Offset, "wait charges before enemy turn");
            var party = ((Mono.Cecil.MethodReference)wait.Single(i => i.OpCode == Mono.Cecil.Cil.OpCodes.Ldftn).Operand).Resolve();
            Assert(party.Body.Instructions.Any(i => name(i) == "Character_LucyC") &&
                wait.Single(i => name(i) == "Find").Next.OpCode == Mono.Cecil.Cil.OpCodes.Brtrue,
                "LucyC excludes the AP route");
            var use = module.GetType("BattleAlly").Methods.Single(m => m.Name == "UseSkill" &&
                m.Parameters.Count == 2 && m.Parameters[1].ParameterType.FullName.Contains("<BattleChar>")).Body.Instructions;
            var check = use.Single(i => name(i) == "PhoenixPassiveDontAct");
            var refuse = use.Single(i => name(i) == "PhoenixDontAct");
            Assert(use.Single(i => name(i) == "UseSkillAfter").Offset < check.Offset &&
                check.Next.OpCode == Mono.Cecil.Cil.OpCodes.Brfalse_S && check.Offset < refuse.Offset &&
                name(refuse.Next) == "DelayInput" && refuse.Next.Next.OpCode == Mono.Cecil.Cil.OpCodes.Ret &&
                refuse.Next.Next.Offset < use.Single(i => name(i) == "UseSkill").Offset, "charged Phoenix refusal skips dispatch");
            var list = module.GetType("SelectSkillList");
            var hide = list.NestedTypes.Single(t => t.Name.Contains("Co_Hide")).Methods.Single(m => m.Name == "MoveNext");
            Assert(hide.Body.Instructions.Count(i => name(i) == "Hide" && i.OpCode == Mono.Cecil.Cil.OpCodes.Stfld) == 2 &&
                !hide.Body.Instructions.Any(i => name(i) == "ForceDelete") &&
                list.Methods.Single(m => m.Name == "CancelButton").Body.Instructions.Any(i => name(i) == "ForceDelete"),
                "toggle retains the window, cancel deletes it");
        }
    }

    private static void PaidWaitAndDefeat()
    {
        Assert(BattleActionGate.PaidWaitAllowed(0, 1, false) && BattleActionGate.PaidWaitAllowed(-1, 2, false) &&
            !BattleActionGate.PaidWaitAllowed(0, 1, true) && !BattleActionGate.PaidWaitAllowed(0, 0, false) &&
            !BattleActionGate.PaidWaitAllowed(1, 1, false), "paid eligibility");
        var before = MakeSnap(100, "h100", true, "READY", new List<int>()).state;
        var after = MakeSnap(104, "later", true, "READY", new List<int>()).state;
        before.turnActions = new TurnActionsDto();
        after.turnActions = new TurnActionsDto { turnUseWaitNum = 1 };
        Assert(CommandExecutor.CheckWaitTurnObserved(before, after).Kind != EffectObservationKind.Confirmed, "no AP charge");
        after.mana.current--;
        Assert(CommandExecutor.CheckWaitTurnObserved(before, after).EvidenceType == "WAIT_TURN_USED", "paid wait");
        after.turnActions.turnUseWaitNum = 0;
        Assert(CommandExecutor.CheckWaitTurnObserved(before, after).Kind != EffectObservationKind.Confirmed, "AP drift alone");
        Assert(BattleTerminalSettlement.WaitCommitted(before, 1, 0, 1, 2) &&
            !BattleTerminalSettlement.WaitCommitted(before, 1, 0, 1, 3) &&
            !BattleTerminalSettlement.WaitCommitted(before, 2, 0, 1, 2), "bound paid wait");
        before.turnActions.waitCount = 1;
        Assert(BattleTerminalSettlement.WaitCommitted(before, 1, 0, 1, 3) &&
            !BattleTerminalSettlement.WaitCommitted(before, 1, 0, 0, 3), "bound free wait");
        before.victoryQueue = EndgameTrueEndingActions.MasterQueue;
        after.inBattle = false;
        after.battleEnded = true;
        var victory = BattleTerminalSettlement.ProgramMasterVictoryProgress("wait_turn", before, after,
            "WAIT_TURN_USED", true, true, false);
        Assert(victory != null && victory.NativeVictory && victory.ActionWitness == "WAIT_TURN_USED" &&
            victory.Scene.evidenceType == "PROGRAM_MASTER_BATTLE_VICTORY", "scripted wait handoff");
        Assert(BattleTerminalSettlement.ProgramMasterVictoryProgress("wait_turn", before, after,
            "WAIT_TURN_USED", false, true, false) == null &&
            BattleTerminalSettlement.ProgramMasterVictoryProgress("wait_turn", before, after,
            "WAIT_TURN_USED", true, false, false) == null, "both win and handoff required");
        before.victoryQueue = null;
        var req = new CommandRequest { commandType = "wait_turn", commandId = "wait-defeat" };
        string fp = BridgeProtocol.ComputeRequestFingerprint(req);
        Assert(BattleTerminalSettlement.Record(req, before, fp, "TURN_END_ENTERED_ENEMY_TURN", 1, 1, 101, 102) == null,
            "turn end cannot witness wait");
        var record = BattleTerminalSettlement.Record(req, before, fp, "WAIT_TURN_USED", 1, 1, 101, 102);
        Assert(record != null, "wait defeat recorded");
        after.battleTerminal = record.Clone();
        after.battleId = "foreign";
        Assert(BattleTerminalSettlement.Take(ref record, req, before, after) == null, "foreign defeat");
        after.battleId = before.battleId;
        Assert(BattleTerminalSettlement.Take(ref record, req, before, after) != null && record == null, "consume once");
    }

    private static void AssertTerminalExit(CommandResultDto receipt, DecisionSnapshotDto poll)
    {
        var snapshot = receipt.snapshot;
        var state = snapshot.state;
        Assert(receipt.ok && receipt.status == CommandStatus.Succeeded &&
            state.status == (poll.state.inBattle ? "ended" : "outside") && state.battleId == poll.state.battleId &&
            !state.inBattle && state.battleEnded && snapshot.actionReadiness.battleEnded &&
            !snapshot.actionReadiness.ready && state.sequence == poll.state.sequence &&
            state.stateHash != poll.state.stateHash && state.stateHash == GameStateReader.ComputeStateHash(state) &&
            snapshot.availableActions.stateHash == state.stateHash && receipt.verification.afterStateHash == state.stateHash,
            "only the terminal receipt and its matching hashes describe the completed encounter: " + receipt.commandType);
    }

    private static void TestDefeatReceipt(int end, bool bound, string unloadingCommand = null)
    {
        var request = PlayReq("defeat-exit", 1);
        var before = MakeSnap(100, "h100", true, "READY", new List<int> { 1 });
        bool unloading = unloadingCommand != null;
        var poll = unloading ? MakeSnap(104, null, true, "READY", new List<int> { 1 }) :
            MakeSnap(104, null, false, "NOT_IN_BATTLE", new List<int>(),
                battleId: null, status: "outside", inBattle: false, turn: null);
        if (unloading)
        {
            request.commandType = unloadingCommand;
            if (unloadingCommand == "wait_turn" || unloadingCommand == "end_turn") request.payload = null;
            if (unloadingCommand == "use_fixed_ability") request.payload = new CommandPayload { actorId = "ally_1" };
            if (unloadingCommand == "use_battle_item") request.payload = new CommandPayload { itemSource = "inventory", itemIndex = 0 };
            poll.actionReadiness.actionWindow = true;
            poll.availableActions.canWait = true;
            poll.state.phase = new BattlePhaseDto { actionWindow = true };
            poll.state.turnActions = new TurnActionsDto { canEndTurn = true, canWait = true };
        }
        string witness = request.commandType == "end_turn" ? "TURN_END_ENTERED_ENEMY_TURN" :
            request.commandType == "wait_turn" ? "WAIT_TURN_USED" :
            request.commandType == "use_battle_item" ? "BOUND_ITEM_CONSUMED" : "BOUND_SKILL_USED";
        var terminal = BattleTerminalSettlement.Record(request, before.state, BridgeProtocol.ComputeRequestFingerprint(request),
            witness, end, end, 101, 102);
        poll.state.battleTerminal = terminal.Clone();
        poll.availableActions.stateHash = poll.state.stateHash = GameStateReader.ComputeStateHash(poll.state);
        string original = StateSerializer.SerializeObject(poll);
        var active = typeof(BattleTerminalSettlement).GetField("active", BindingFlags.Static | BindingFlags.NonPublic);
        var lease = Activator.CreateInstance(active.FieldType, true);
        active.FieldType.GetField("terminal", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(lease, terminal);
        var dispatcher = new MainThreadDispatcher();
        var history = new CommandHistoryStore(null);
        var executor = new CommandExecutor(dispatcher, null, null, null, history, (ms, frames) => poll, null,
            (r, play, ms, frames, tracker) =>
            {
                tracker.SetStage(ExecutionStage.Triggered);
                if (bound) active.SetValue(null, lease);
                return CommandExecutor.TriggerOutcome.Success(before);
            }, 1000, 5);
        try
        {
            int status = 0;
            var task = System.Threading.Tasks.Task.Run(() => executor.Execute(request, CancellationToken.None, out status));
            Assert(SpinWait.SpinUntil(() => { dispatcher.Drain(); return task.IsCompleted; }, 3000), "defeat poll completed");
            var result = task.Result;
            Assert(StateSerializer.SerializeObject(poll) == original, "the shared poll must remain unchanged");
            if (!bound)
            {
                Assert(status == 504 && result.status == CommandStatus.OutcomeUnknown &&
                    !result.snapshot.state.battleEnded && !result.snapshot.actionReadiness.battleEnded,
                    "a published terminal alone cannot end another command's battle");
                return;
            }
            CommandResultDto stored;
            Assert(history.TryGet(request.commandId, out stored), "defeat retained");
            foreach (var receipt in new[] { result, stored })
            {
                AssertTerminalExit(receipt, poll);
                var readiness = receipt.snapshot.actionReadiness;
                var actions = receipt.snapshot.availableActions;
                Assert(!readiness.inBattle && readiness.reason == "BATTLE_ENDED" && readiness.actionWindow == false &&
                    !actions.ready && actions.readinessReason == readiness.reason && !actions.canEndTurn && !actions.canWait &&
                    actions.endTurnBlockedReason == readiness.reason && actions.waitBlockedReason == readiness.reason &&
                    actions.sequence == poll.state.sequence && actions.battleId == poll.state.battleId &&
                    actions.cards.Count == 0 && actions.modalActions.Count == 0 && receipt.snapshot.modalSelection == null &&
                    (!unloading || receipt.snapshot.state.phase.actionWindow == false &&
                        !receipt.snapshot.state.turnActions.canEndTurn && !receipt.snapshot.state.turnActions.canWait),
                    "no battle input survives a committed defeat");
                Assert(status == 200 && receipt.snapshot.state.stageBossVictorySurface == null &&
                    receipt.verification.evidenceType == "BATTLE_DEFEAT_SETTLED" &&
                    receipt.verification.battleTerminal.outcome == terminal.outcome &&
                    receipt.verification.beforeStateHash == before.state.stateHash, "bound defeat only");
            }
        }
        finally { BattleTerminalSettlement.Cancel(); }
    }

    private static void AuditWaitPoll(string scenario)
    {
        bool phoenix = scenario.StartsWith("phoenix");
        var before = MakeSnap(100, "h100", true, "READY", new List<int> { 1 });
        before.state.turnActions = new TurnActionsDto { waitCount = 1 };
        var req = PlayReq("audit-" + scenario, 1, 180);
        if (!phoenix) { req.commandType = "wait_turn"; req.payload = null; }
        if (scenario == "phoenixFixed")
        {
            req.commandType = "use_fixed_ability";
            req.payload = new CommandPayload { actorId = "ally_1" };
        }
        var progress = new BattleTerminalSettlement.ScriptedBattleProgress {
            PhoenixRefused = phoenix && scenario != "phoenixNormal", NativeVictory = scenario != "early",
            ActionWitness = phoenix ? (scenario == "phoenixNormal" ? "BOUND_SKILL_USED" : null) :
                scenario == "missing" ? null : "WAIT_TURN_USED" };
        int polls = 0;
        var dispatcher = new MainThreadDispatcher();
        using (var stop = new ManualResetEventSlim())
        {
            var thread = new Thread(() => { while (!stop.IsSet) { dispatcher.Drain(); Thread.Sleep(1); } });
            thread.Start();
            try
            {
                var executor = new CommandExecutor(dispatcher, null, null, null, new CommandHistoryStore(null),
                    (ms, frames) => {
                        polls++;
                        var next = MakeSnap(100 + polls, "later", phoenix && scenario != "phoenix", "READY",
                            new List<int>(), inBattle: phoenix, battleEnded: !phoenix);
                        if (scenario == "foreign") next.state.battleId = "other";
                        if (scenario == "stage" && polls > 1) next.state.stageBossVictorySurface = "dialogue";
                        if (!phoenix && scenario != "stage") next.state.victoryRewardReady = true;
                        return next;
                    }, null, (r, play, ms, frames, tracker) => {
                        tracker.SetStage(ExecutionStage.Triggered);
                        return CommandExecutor.TriggerOutcome.Success(before);
                    }, 1000, 5, scriptedProgressOverride: (r, origin, latest) => progress);
                int code;
                var result = executor.Execute(req, CancellationToken.None, out code);
                if (phoenix && scenario != "phoenixNormal")
                    Assert(code == 409 && !result.ok && !result.retryable && result.errorCode == "PHOENIX_DONT_ACT" &&
                        !result.verification.effectObserved && polls == 1, "refusal overrides hand removal");
                else if (scenario == "stage" || scenario == "reward" || phoenix)
                    Assert(result.ok && result.verification.evidenceType == (phoenix ? "PLAY_CARD_REMOVED" :
                        scenario == "stage" ? "STAGE_BOSS_VICTORY_HANDOFF" : "WAIT_TURN_USED"), scenario + result.errorCode);
                else Assert(!result.ok && result.status == CommandStatus.OutcomeUnknown, scenario);
            }
            finally { stop.Set(); thread.Join(); }
        }
    }

    private static void HiddenSelectionRecovery()
    {
        var before = MakeSnap(100, "h100", false, BattleActionGate.SkillModalReason, new List<int>());
        before.modalSelection = new ModalSelectionDto { modalType = "SelectSkillList" };
        var after = MakeSnap(101, "later", false, "MODAL_SKILL_SELECT_HIDDEN", new List<int>());
        after.actionReadiness.modalState = "UNKNOWN";
        string reason;
        Assert(BattleActionGate.SkillModalState(true, false) == "HIDDEN" &&
            !BattleActionGate.IsModalStateSafeForNormalAction("UNKNOWN", out reason) &&
            CommandExecutor.CheckModalSelectionObserved(null, before, after).Kind != EffectObservationKind.Confirmed,
            "hidden remains blocking");
        Assert(BattleActionGate.SkillModalState(true, true) == "OPEN", "native show restores selection");
        after.actionReadiness = new ActionReadinessDto { modalState = BattleActionGate.SkillModalState(false, false), ready = true };
        Assert(CommandExecutor.CheckModalSelectionObserved(null, before, after).Kind == EffectObservationKind.Confirmed,
            "released window closes");
    }

    private static void TestFieldWalkWindows()
    {
        foreach (var ui in new UI[] { Blank<UseNecklaceUI>(), Blank<RandomEventUI>(),
            Blank<FieldEventSelect>(), Blank<RewardInven>(), Blank<StoreUIMain>(),
            Blank<SelectSkillList>(), Blank<SelectItemUI>(), Blank<SelectButtons>() })
            Assert(WorldActionExecutor.StopsFieldWalk(ui), ui.GetType().Name);
        Assert(!WorldActionExecutor.StopsFieldWalk(Blank<CampUI>()), "Camp still requires the visible menu witness.");
    }

    private static void TestWaypointSteering()
    {
        var target = new Vector2(4, 0);
        Vector2 direction;
        var straight = new WaypointSteering();
        for (int i = 0; i < 100; i++)
            Assert(straight.Next(new Vector2(i * .03f, 0), target, .02f, false, out direction)
                == WaypointSteering.Step.Forward, "Cumulative progress must not start a detour.");

        foreach (bool through in new[] { true, false })
        {
            var stuck = new WaypointSteering();
            bool left = false, right = false;
            var step = WaypointSteering.Step.Forward;
            for (int i = 0; i < 110; i++)
            {
                step = stuck.Next(new Vector2(0, i % 2 == 0 ? .05f : -.05f), target, .02f, through, out direction);
                if (step == WaypointSteering.Step.Pass || step == WaypointSteering.Step.Blocked) break;
                left |= direction.y > .9f;
                right |= direction.y < -.9f;
            }
            Assert(through ? step == WaypointSteering.Step.Pass && stuck.Attempts == 0 :
                step == WaypointSteering.Step.Blocked && left && right && stuck.Attempts == 2,
                "Jitter cannot buy unlimited time or stand in for required contact.");
        }
    }

    private static void TestContactSteering()
    {
        Vector2 direction;
        foreach (var aim in new[] { new Vector2(-2, 0), new Vector2(0, -2) })
        {
            var corner = new WaypointSteering(forward => -forward);
            direction = Vector2.zero;
            for (int i = 0; i < 100 && corner.Attempts < 3; i++)
                corner.Next(Vector2.zero, aim, .02f, false, out direction);
            Assert(Vector2.Dot(direction, aim) == 0 && direction.magnitude > .9f, "Follow the contact tangent.");
            corner.Next(direction * 1.8f, aim, .02f, false, out direction);
            Assert(direction == aim.normalized, "Round the corner before steering back.");
        }
        // Replay the observed R24 contact direction, then a permanently sealed corner.
        var wall = new WaypointSteering(forward => Vector2.down);
        var position = new Vector2(8.132f, 12.312f);
        var target = position + new Vector2(-.2f, 1f);
        var step = WaypointSteering.Step.Forward;
        for (int i = 0; i < 125; i++)
        {
            step = wall.Next(position, target, .02f, false, out direction);
            if (wall.Attempts == 3 && step == WaypointSteering.Step.Sidestep)
                Assert(direction == Vector2.left, "Follow the blocking face toward the target.");
            if (step == WaypointSteering.Step.Blocked) break;
        }
        Assert(wall.Attempts == 3 && step == WaypointSteering.Step.Blocked,
            "Contact does not grant unlimited recovery.");
    }

    private static void TestFormerBareWorldActions()
    {
        foreach (string command in new[] { "field_event_reroll", "field_event_choose", "select_button_click",
            "result_continue", "mode_select", "pre_run_random_select", "pre_run_toggle_difficulty",
            "pre_run_toggle_mode", "ui_click_button" })
            Assert(WorldActionExecutor.UsesFrameSettlement(command), command + " uses frame settlement");

        Assert(WorldActionExecutor.FieldEventRerollObserved(true, true, 1, 0, true),
            "A reroll spends one use and replaces rows in the bound chooser.");
        Assert(!WorldActionExecutor.FieldEventRerollObserved(true, true, 2, 2, true), "Rows alone do not prove reroll.");
        Assert(!WorldActionExecutor.FieldEventRerollObserved(true, true, 2, 0, true), "Unexpected spend is ambiguous.");
        Assert(!WorldActionExecutor.FieldEventRerollObserved(true, true, 2, 1, false), "Spend alone does not prove completion.");
        Assert(!WorldActionExecutor.FieldEventRerollObserved(false, true, 2, 1, true), "Wrong chooser.");
        Assert(!WorldActionExecutor.FieldEventRerollObserved(true, false, 2, 1, true), "Wrong run.");

        var foreground = new object();
        Assert(!WorldActionExecutor.ButtonWindowChanged(false, false, foreground, foreground), "Unchanged button window.");
        Assert(!WorldActionExecutor.ButtonWindowChanged(false, false, foreground, null), "No active destination.");
        Assert(WorldActionExecutor.ButtonWindowChanged(true, false, foreground, null), "Bound window closed.");
        Assert(WorldActionExecutor.ButtonWindowChanged(false, false, foreground, new object()), "New foreground instance.");
        Assert(WorldActionExecutor.ButtonWindowChanged(false, true, foreground, foreground), "Scene changed.");

        var before = new WorldSnapshotDto { sceneMode = "run_result", stateHash = "result_before" };
        var latest = new WorldSnapshotDto { sceneMode = "run_result", stateHash = "result_after" };
        bool sourceClosed = false, sceneChanged = false;
        var result = WorldActionExecutor.VerifyTransition(before, "continue", "RESULT_CONTINUED",
            "RESULT_CONTINUE_UNVERIFIED", "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT",
            observation => WorldActionExecutor.ResultContinueObserved(sourceClosed, sceneChanged));
        Assert(!result.customSettleEvaluator(latest, false).done, "Unrelated hash change does not settle the result.");
        var unknown = result.customSettleEvaluator(latest, true);
        Assert(unknown.status == CommandStatus.OutcomeUnknown && unknown.errorCode == "RESULT_CONTINUE_UNVERIFIED",
            "Missing result proof reports its own timeout.");
        sourceClosed = true;
        Assert(result.customSettleEvaluator(latest, false).ok, "Original result closed.");
        sourceClosed = false;
        sceneChanged = true;
        Assert(!result.customSettleEvaluator(null, false).done, "An unreadable destination cannot settle.");
        Assert(result.customSettleEvaluator(latest, false).ok, "Result continued to next scene.");
    }

    private static void TestSaveBinding()
    {
        var a = new SaveBinding { manager = Blank<SaveManager>(), run = Blank<TempSaveData>(),
            data = Blank<NewSaveData>(), slot = Blank<SaveSlotData>(), number = 2 };
        Func<SaveBinding> copy = () => new SaveBinding { manager = a.manager, run = a.run, data = a.data, slot = a.slot, number = 2 };
        Assert(a.Matches(copy()) && !a.Matches(null), "save binding required");
        foreach (Action<SaveBinding> change in new Action<SaveBinding>[] {
            b => b.manager = Blank<SaveManager>(), b => b.run = Blank<TempSaveData>(),
            b => b.data = Blank<NewSaveData>(), b => b.slot = Blank<SaveSlotData>(), b => b.number++ })
        {
            var b = copy(); change(b); Assert(!a.Matches(b), "replaced save");
        }
    }

    private static void TestRewardHandoff()
    {
        var save = new SaveBinding { manager = Blank<SaveManager>(), run = Blank<TempSaveData>(),
            data = Blank<NewSaveData>(), slot = Blank<SaveSlotData>(), number = 2 };
        var owner = new BattleTerminalSettlement.RewardOwner { save = save, field = Blank<FieldSystem>(),
            battle = Blank<BattleSystem>(), inventory = Blank<InventoryManager>(), queue = "King",
            items = new List<ItemBase> { Blank<ItemBase>() } };
        Assert(owner.Matches(save, owner.battle, owner.field, "King", owner.inventory, owner.items), "same window");
        Assert(!owner.Matches(null, owner.battle, owner.field, "King", owner.inventory, owner.items) &&
            !owner.Matches(save, Blank<BattleSystem>(), owner.field, "King", owner.inventory, owner.items) &&
            !owner.Matches(save, owner.battle, null, "King", owner.inventory, owner.items) &&
            !owner.Matches(save, owner.battle, owner.field, "Azar", owner.inventory, owner.items) &&
            !owner.Matches(save, owner.battle, owner.field, "King", Blank<InventoryManager>(), owner.items) &&
            !owner.Matches(save, owner.battle, owner.field, "King", owner.inventory, owner.items.ToList()),
            "replaced context or copied container");
        owner.items.Clear();
        Assert(!owner.Matches(save, owner.battle, owner.field, "King", owner.inventory, owner.items), "already claimed");
    }

    private static void TestObscuredReward()
    {
        var route = new FakeRoutePrimitives { RewardActive = true };
        foreach (string mode in new[] { "modal_popup", "dialogue", "battle" })
        foreach (string cmd in new[] { "reward_claim_all", "reward_close", "reward_claim_item" })
        using (var h = new WorldFrameHarness(cmd, null, route: route,
            snapshot: new WorldSnapshotDto { sceneMode = mode, stateHash = "current" },
            published: new WorldActionDto { commandType = cmd, payload = { { "itemIndex", 0 } } }))
        {
            h.Tick(1, 0);
            var result = h.Receipt();
            Assert(h.HttpStatus == 409 && result.errorCode == "REWARD_NOT_ACTIVE" && route.RewardClaimInvokeCount == 0,
                mode + " must block " + cmd + " before native calls: " + result.errorCode);
        }
    }

    private static WorldSnapshotDto RewardCancelSnapshot(bool open)
    {
        var snap = new WorldSnapshotDto { sceneMode = "reward", sessionId = "same", endgameInputInstance = 12,
            rewardDetail = new RewardStateDto { itemCount = 1, cancelConfirmOpen = open,
                items = { new WorldItemDto { index = 4, key = "box", stackCount = 1 } } } };
        if (open) WorldStateReader.PublishRewardCancel(snap, true, true);
        snap.stateHash = WorldStateReader.ComputeWorldStateHash(snap);
        return snap;
    }

    private static void TestRewardCancelDecision()
    {
        var snap = RewardCancelSnapshot(true);
        var actions = snap.availableWorldActions;
        Assert(actions.Count == 2 && actions[0].commandType == "world_cancel_ui" &&
            actions[1].commandType == "reward_close" &&
            (string)actions[1].payload["mode"] == WorldActionExecutor.AbandonRewards, "only two native choices");
        var req = new CommandRequest { expectedStateHash = snap.stateHash, payload = new CommandPayload() };
        foreach (string cmd in new[] { "reward_close", "reward_claim_all", "reward_claim_item", "discard_inventory_item" })
        {
            req.commandType = cmd;
            Assert(!WorldActionExecutor.CanResolveRewardCancel(snap, req), "no implicit abandon or covered input " + cmd);
        }
        req.commandType = "world_cancel_ui";
        Assert(WorldActionExecutor.CanResolveRewardCancel(snap, req), "back keeps loot");
        req.commandType = "reward_close";
        req.payload.mode = WorldActionExecutor.AbandonRewards;
        Assert(WorldActionExecutor.CanResolveRewardCancel(snap, req), "explicit abandon");
        req.payload.itemIndex = 0;
        Assert(!WorldActionExecutor.CanResolveRewardCancel(snap, req), "extra payload field");
        req.payload.itemIndex = null;
        actions[1].payload.Clear();
        Assert(!WorldActionExecutor.CanResolveRewardCancel(snap, req), "plain close is not an abandon advertisement");
        actions[1].payload.Add("mode", WorldActionExecutor.AbandonRewards);
        req.expectedStateHash = null;
        Assert(!WorldActionExecutor.CanResolveRewardCancel(snap, req), "no unbound abandon");
        req.expectedStateHash = snap.stateHash;
        snap.endgameInputInstance++;
        snap.stateHash = WorldStateReader.ComputeWorldStateHash(snap);
        Assert(!WorldActionExecutor.CanResolveRewardCancel(snap, req), "identical replacement is stale");
        actions.Clear();
        WorldStateReader.PublishRewardCancel(snap, false, false);
        Assert(actions.Count == 0 && snap.decisionReadiness == "TRANSITIONING", "no speculative buttons");
    }

    private static void TestPopupBackPolicy()
    {
        int calls = 0;
        var popup = new WorldSnapshotDto { sceneMode = "modal_popup", activeUiType = "UI" };
        WorldStateReader.PublishPopupCancel(popup, typeof(UI), true);
        var blocked = WorldActionExecutor.CancelPopupByBack(popup, "UI", true, () => calls++, () => true);
        Assert(popup.availableWorldActions.Count == 0 && !blocked.triggered && blocked.httpStatusCode == 409 &&
            blocked.errorCode == "CANCEL_UNAVAILABLE" && calls == 0, "disabled Back has no fallback");
        WorldStateReader.PublishPopupCancel(popup, typeof(UI), false);
        bool closed = false;
        var pending = WorldActionExecutor.CancelPopupByBack(popup, "UI", false, () => calls++, () => closed);
        Assert(popup.availableWorldActions.Single().commandType == "world_cancel_ui" &&
            pending.triggered && calls == 1, "ordinary Back exactly once");
        popup.stateHash = "still-open";
        Assert(!pending.customSettleEvaluator(popup, false).done, "Back alone does not prove closure");
        closed = true;
        Assert(pending.customSettleEvaluator(FrameSnapshot("camp"), false).done, "closed popup settles");
        foreach (var type in new[] { typeof(UnlockWindow), typeof(UI_EnforceComplete) })
        {
            popup.availableWorldActions.Clear();
            WorldStateReader.PublishPopupCancel(popup, type, true);
            Assert(popup.availableWorldActions.Single().commandType == "world_cancel_ui", "dedicated " + type.Name);
        }
    }

    private static void TestBoundDrawChoice()
    {
        var draw = new DrawEvidenceDto { stage = "SELECTION_PENDING", operationId = "op", candidateSetId = "set",
            drawVersion = "v", candidates = new List<DrawCandidateDto> { new DrawCandidateDto { candidateId = "choice" } } };
        var snap = new WorldSnapshotDto { sceneMode = "select_skill",
            writeProtection = new WorldWriteProtectionDto { drawWriteBlocked = true, draw = draw },
            selectSkill = new ModalSelectionDto { optionsComplete = false, canCancel = true } };
        WorldStateReader.PopulateSelectSkillActions(snap);
        WorldStateReader.ApplyDrawProtection(snap, snap.writeProtection);
        var action = snap.availableWorldActions.Single();
        Assert(snap.decisionReadiness == "READY" && action.commandType == "world_select_skill" &&
            Equals(action.payload["drawCandidateId"], "choice") && action.payload.Count == 4,
            "Draw uses only its owned candidate set");
    }

    private static void TestSkillChoiceCompleteness()
    {
        var modal = MakeModal("skill", 2, new ModalOptionDto { optionId = "opt", interactable = true });
        modal.rawOptionCount = 2;
        modal.unreadableOptionCount = 1;
        modal.optionsComplete = false;
        var snap = new WorldSnapshotDto { sceneMode = "select_skill", selectSkill = modal, stateHash = "h" };
        WorldStateReader.PopulateSelectSkillActions(snap);
        Assert(snap.decisionReadiness == "UNREADABLE_DECISION" && snap.availableWorldActions.Count == 0,
            "no partial world choice or cancel");
        foreach (string cmd in new[] { "world_select_skill", "world_cancel_ui" })
        using (var h = new WorldFrameHarness(cmd, null, snap, published: new WorldActionDto { commandType = cmd }))
        {
            h.Tick(1, 0);
            Assert(h.Receipt().errorCode == "STALE_MODAL_STATE" && h.HttpStatus == 409, "no direct " + cmd);
        }
        var battle = MakeSnap(130, "h130", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 1 }, modalType: "SelectSkillList");
        battle.modalSelection = modal;
        var cancel = new CommandRequest { commandType = "select_modal_skill",
            payload = new CommandPayload { modalSessionId = "skill", modalRevision = 2, modalCancel = true } };
        ModalOptionDto option; int http; string code, message;
        Assert(!CommandExecutor.ValidateModalSelectionRequest(cancel, battle, out option, out http, out code, out message)
            && code == "STALE_MODAL_STATE", "incomplete battle cancel");
        modal.optionsComplete = true;
        modal.rawOptionCount = 1;
        modal.unreadableOptionCount = 0;
        Assert(CommandExecutor.ValidateModalSelectionRequest(cancel, battle, out option, out http, out code, out message),
            "complete battle cancel");
        var complete = new WorldSnapshotDto { sceneMode = "select_skill", selectSkill = modal };
        WorldStateReader.PopulateSelectSkillActions(complete);
        Assert(complete.availableWorldActions.Select(a => a.commandType).SequenceEqual(
            new[] { "world_select_skill", "world_cancel_ui" }), "complete world choice and cancel");
    }

    private static void TestRewardCancelTransition()
    {
        var before = RewardCancelSnapshot(false);
        var after = RewardCancelSnapshot(true);
        Assert(WorldActionExecutor.RewardCancelChanged(before, after) &&
            WorldActionExecutor.RewardCancelChanged(after, before), "open and dismiss are distinct from closure");
        Assert(!WorldActionExecutor.RewardCancelChanged(before, before), "no transition");
        after.endgameInputInstance++;
        Assert(!WorldActionExecutor.RewardCancelChanged(before, after), "different panel");
        after.endgameInputInstance--;
        after.sessionId = "other";
        Assert(!WorldActionExecutor.RewardCancelChanged(before, after), "different session");
        after.sessionId = before.sessionId;
        after.rewardDetail.items[0].stackCount++;
        Assert(!WorldActionExecutor.RewardCancelChanged(before, after), "quantity changed");
        after.rewardDetail.items[0].stackCount--;
        after.rewardDetail.items[0].index++;
        Assert(!WorldActionExecutor.RewardCancelChanged(before, after), "slot changed");
    }

    private static void TestCreditConfirmation()
    {
        var credit = new WorldItemDto { key = GameDataEditor.GDEItemKeys.Item_Misc_TimeMoney, stackCount = 3 };
        var snap = new WorldSnapshotDto { sceneMode = "reward", unitySceneName = "Battle",
            runMeta = new RunMetaDto { stageKey = "MasterMap2", bossClear = true },
            endgameInputInstance = 42, inventoryFreeSlots = 0,
            rewardDetail = new RewardStateDto { itemCount = 1, items = { credit } } };
        Assert(WorldStateReader.CreditOnly(snap.rewardDetail), "credit-only panel");
        WorldStateReader.PublishCreditConfirmation(snap, false);
        Assert(snap.availableWorldActions.Count == 0 && snap.decisionReadiness == "TRANSITIONING", "animation");
        snap.decisionReadiness = "READY";
        WorldStateReader.PublishCreditConfirmation(snap, true);
        snap.stateHash = WorldStateReader.ComputeWorldStateHash(snap);
        var request = new CommandRequest { commandType = "reward_claim_all", expectedStateHash = snap.stateHash };
        Assert(WorldActionExecutor.CanConfirmCredit(snap, request) && snap.availableWorldActions.Single().label == "确定",
            "one confirmation even with a full bag");
        snap.endgameInputInstance++;
        Assert(WorldStateReader.ComputeWorldStateHash(snap) != snap.stateHash, "replacement panel changes hash");
        foreach (string command in new[] { "reward_close", "reward_claim_item", "world_cancel_ui", "discard_inventory_item" })
        {
            request.commandType = command;
            Assert(!WorldActionExecutor.CanConfirmCredit(snap, request), "cannot substitute " + command);
        }
        request.commandType = "reward_claim_all";
        request.expectedStateHash = null;
        Assert(!WorldActionExecutor.CanConfirmCredit(snap, request), "unbound confirmation");
        credit.stackCount = 0;
        Assert(!WorldStateReader.CreditOnly(snap.rewardDetail), "zero");
        credit.stackCount = 3;
        snap.rewardDetail.items.Add(new WorldItemDto { key = "potion" });
        Assert(!WorldStateReader.CreditOnly(snap.rewardDetail), "mixed reward");
    }

    private static void TestOverworldMapReadiness()
    {
        var initializing = new OverworldMapDto { stageKey = "Stage_Camp", isCamp = true };
        var json = Newtonsoft.Json.Linq.JObject.Parse(StateSerializer.SerializeObject(initializing));
        Assert(!(bool)json["movementLocked"] && !(bool)json["mapReady"], "early map DTO publishes false readiness");
        Assert(!WorldStateReader.IsOverworldMapReady(null, 0, 0, true), "null MapObject is unready");

        var tiles = new MapTile[1, 1];
        Assert(!WorldStateReader.IsOverworldMapReady(tiles, 0, 0, true), "allocated map without tiles is unready");
        tiles[0, 0] = Blank<MapTile>();
        Assert(!WorldStateReader.IsOverworldMapReady(tiles, 0, 0, true), "tile without info is unready");
        tiles[0, 0].Info = Blank<TileInfo>();
        Assert(!WorldStateReader.IsOverworldMapReady(tiles, 1, 0, true), "player outside the map is unready");
        Assert(!WorldStateReader.IsOverworldMapReady(tiles, 0, 0, false), "map without a ready player and controller is unready");
        Assert(WorldStateReader.IsOverworldMapReady(tiles, 0, 0, true), "populated map and ready player confirm readiness");
        Assert(WorldStateReader.IsOverworldMapReady(tiles, 0, 0, false, true), "open map can read the hidden player's tile");
        Assert(!WorldStateReader.IsOverworldMapReady(null, 0, 0, false, true), "open map still requires MapObject");
        Assert(!WorldStateReader.IsOverworldMapReady(tiles, 0, 1, false, true), "open map still requires in-bounds coordinates");
        tiles[0, 0].Info = null;
        Assert(!WorldStateReader.IsOverworldMapReady(tiles, 0, 0, false, true), "open map still requires tile info");
    }

    private static void TestSettlementLedger()
    {
        var r = Blank<TempSaveData>();
        var d = Blank<NewSaveData>();
        var c = Blank<Character>();
        r.PartyPlusStat = Blank<Stat>(); c.OriginStat = Blank<Stat>();
        c.Equip = new List<ItemBase>(); c.SkillDatas = new List<CharInfoSkillData>(); c.Buffs_Field = new List<Buff>();
        d.VendingItems = new List<string>(); d.VendingBuyItems = new List<string>(); d.FriendShipItems = new List<FriendShipItem>();
        r.Inventory = new List<ItemBase>(); r.ActiveInventory = new List<ItemBase>(); r.Passive_Itembase = new List<ItemBase>();
        r.UseItemKeys = new List<string>(); r.Party = new List<Character> { c }; r.LucyInfo = c;
        r.LucySkills = new List<string>(); r.LucyBuffs = new List<Buff>(); r.FieldBuffs = new List<Buff>();
        var item = Blank<Item_Active>(); item.itemkey = "key"; item.StackCount = 2; r.Inventory.Add(item);
        var skill = Blank<CharInfoSkillData>(); c.SkillDatas.Add(skill);
        Func<ProtectedLedger> read = () => ProtectedLedger.CaptureRun(r, d, true);
        foreach (Action change in new Action[] { () => r._Gold++, () => r._Soul++, () => r.ArkKeyOn = !r.ArkKeyOn,
            () => c.Hp--, () => c.Incapacitated = !c.Incapacitated, () => item.StackCount--, () => item._ChargeNow--,
            () => c.BasicSkill = skill, () => skill.SKillExtended = Blank<SkillEn_TauntTargetDamage>(),
            () => { r.Inventory.Clear(); c.Equip.Add(item); }, () => r.Passive_Itembase.Add(Blank<Item_Passive>()),
            () => d.FriendShipItems.Add(new FriendShipItem { Key = "gift", Stack = 1 }), () => r.LucySkills.Add("new") })
        {
            var before = read();
            Assert(before.Same(read()), "unchanged ledger");
            change();
            var after = read();
            Assert(!before.Same(after) && !after.Same(before), "bidirectional ledger delta");
        }
    }

    public sealed class ObservedInstruction
    {
        public System.Reflection.Emit.OpCode opcode;
        public object operand;
        public ObservedInstruction(System.Reflection.Emit.OpCode opcode, object operand)
        { this.opcode = opcode; this.operand = operand; }
    }

    private static void TestCommitMarkers()
    {
        var battle = typeof(BattleSystem);
        var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(battle.Assembly.Location);
        var nativeBattle = assembly.MainModule.GetType("BattleSystem");
        var emitCodes = typeof(System.Reflection.Emit.OpCodes).GetFields()
            .Where(f => f.FieldType == typeof(System.Reflection.Emit.OpCode))
            .Select(f => (System.Reflection.Emit.OpCode)f.GetValue(null)).ToDictionary(op => op.Name);
        var flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (var path in new[] { "<LoseBattle>d__224", "<Co_CanDefeatBattleEnd>d__260" })
        {
            var original = nativeBattle.NestedTypes.Single(t => t.Name == path).Methods.Single(m => m.Name == "MoveNext");
            var method = battle.GetNestedType(path, flags).GetMethod("MoveNext", flags);
            var body = original.Body.Instructions.Select(i => {
                var call = i.Operand as Mono.Cecil.MethodReference;
                object target = null;
                if (call != null && call.FullName == "System.Void DataCollectMgr::GameEnd(System.Boolean)")
                    target = typeof(DataCollectMgr).GetMethod("GameEnd", flags);
                if (call != null && call.FullName == "System.Void BattleSystem::BattleEnd(System.Boolean,System.Boolean)")
                    target = battle.GetMethod("BattleEnd", flags);
                return new ObservedInstruction(emitCodes[i.OpCode.Name], target);
            }).ToList();
            var patched = BattleTerminalSettlement.MarkCommit(body, method).ToList();
            int commit = patched.FindIndex(i => i.operand is MethodInfo && ((MethodInfo)i.operand).Name == "Commit");
            Assert(commit >= 3 && patched[commit-3].operand is MethodInfo && patched.Count == body.Count + 3, "observer after exact call");
            body.RemoveAll(i => i.operand != null);
            bool refused = false;
            try { BattleTerminalSettlement.MarkCommit(body, method).ToList(); }
            catch (InvalidOperationException) { refused = true; }
            Assert(refused, "no marker for coroutine without commit");
        }
        var step = nativeBattle.NestedTypes.Single(t => t.Name == "<StepStartEndBattle>d__258").Methods.Single(m => m.Name == "MoveNext");
        Assert(step.Body.Instructions.Any(i => i.Operand is Mono.Cecil.MethodReference &&
            ((Mono.Cecil.MethodReference)i.Operand).FullName == "System.Void PauseWindow::ReturnToMainDel()"), "editor cancellation path");
        Assert(nativeBattle.Methods.Single(m => m.Name == "WinCheck").Body.Instructions.Any(i =>
            i.Operand is Mono.Cecil.MethodReference && ((Mono.Cecil.MethodReference)i.Operand).Name == "tutorialheal"), "tutorial cancellation path");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void TestCommitTranspilerPatchInfoRoundtrip()
    {
        var transpiler = BattleTerminalSettlement.CommitTranspiler();
        var harmony = typeof(HarmonyLib.PatchInfo).Assembly;
        Assert(harmony.GetName().Version == new Version(2, 4, 3, 0), "use the packaged Harmony 2.4.3");
        var info = new HarmonyLib.PatchInfo();
        var add = typeof(HarmonyLib.PatchInfo).GetMethod("AddTranspilers", BindingFlags.Instance | BindingFlags.NonPublic);
        add.Invoke(info, new object[] { "LocalResearch.GameBridge.Terminal", new[] { new HarmonyLib.HarmonyMethod(transpiler) } });
        Assert(info.transpilers.Single().PatchMethod == transpiler && !transpiler.ContainsGenericParameters,
            "the registered transpiler is closed before serializing");

        var serialization = harmony.GetType("HarmonyLib.PatchInfoSerialization", true);
        const BindingFlags staticMethods = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var bytes = serialization.GetMethod("Serialize", staticMethods).Invoke(null, new object[] { info });
        var restored = (HarmonyLib.PatchInfo)serialization.GetMethod("Deserialize", staticMethods).Invoke(null, new[] { bytes });
        var method = restored.transpilers.Single().PatchMethod;
        Assert(method == transpiler && !method.ContainsGenericParameters,
            "Harmony resolves the same closed method after its PatchInfo roundtrip");

        var flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        var moveNext = typeof(BattleSystem).GetNestedType("<LoseBattle>d__224", flags).GetMethod("MoveNext", flags);
        var gameEnd = typeof(DataCollectMgr).GetMethod("GameEnd", flags, null, new[] { typeof(bool) }, null);
        var body = new[] {
            new HarmonyLib.CodeInstruction(System.Reflection.Emit.OpCodes.Nop),
            new HarmonyLib.CodeInstruction(System.Reflection.Emit.OpCodes.Ldc_I4_0),
            new HarmonyLib.CodeInstruction(System.Reflection.Emit.OpCodes.Call, gameEnd)
        };
        var marked = ((IEnumerable<HarmonyLib.CodeInstruction>)method.Invoke(null, new object[] { body, moveNext })).ToList();
        Assert(marked.Count == 6 && ReferenceEquals(marked[2], body[2]) &&
            ((MethodInfo)marked[5].operand).Name == "Commit", "the restored method can emit the defeat marker");
    }

    private static WorldSnapshotDto ArkPassageFrame(long sequence, string mode)
    {
        return new WorldSnapshotDto
        {
            sessionId = "ark-session", sequence = sequence, sceneMode = mode, unitySceneName = "Field", stateHash = "939e2be3aea6f9d0",
            runMeta = new RunMetaDto(), ark = mode == "ark" ? new ArkStateDto() : null,
            party = new List<PartyMemberDto> { new PartyMemberDto { key = "Priest" }, new PartyMemberDto { key = "MissChain" } },
            lucySkills = new List<string> { "S_LucySwimDLC_0" }
        };
    }

    private static void TestBedroomExitApproach()
    {
        // Build 27371340. At the south wall diagonal input would hit the sloping
        // edge ending at (-36.86, 0.417). The narrowest ceiling is at y=1.023.
        var door = new Vector2(-33.282f, 0.76f);
        foreach (var start in new[] { new Vector2(-38.14f, -0.9f), new Vector2(-42f, 1.2f),
            new Vector2(-38.14f, 0.586f), new Vector2(-36.45f, 0.63f), new Vector2(-35f, 1.58f) })
        {
            var position = start;
            for (int i = 0; i < 60; i++)
            {
                var motion = WorldActionExecutor.BedroomExitMotion(position, door);
                if (motion.x != 0)
                {
                    Assert(motion.x == 1 && motion.y == 0 && position.y - 0.2f > 0.417f &&
                        position.y + 0.2f < 1.023f, "the player's circle fits through the passage before moving east");
                    break;
                }
                Assert(i < 59 && motion.y * (door.y - position.y) > 0 && Math.Abs(motion.y) <= 1,
                    "bounded vertical input must converge from either side of the door");
                position.y += motion.y * 0.17f;
            }
        }
    }

    private static void TestArkPassageNotInvoked()
    {
        foreach (string stop in new[] { "blocked", "timeout", "field", "source", "binding", "ledger", "save", "party" })
        {
            var job = new WorldActionExecutor.LocomotionJob(10000)
                { Passage = stop == "party" ? ArkPassage.ExpeditionPortal : ArkPassage.BedroomExit };
            int calls = 0, probes = 0;
            using (var h = new WorldFrameHarness("field_interact_object", before =>
                WorldActionExecutor.PendingArkPassage(before, job,
                    (after, timeout) => { probes++; return WorldActionExecutor.CustomSettleDecision.Continue(); }),
                ArkPassageFrame(21, "ark")))
            {
                h.Tick(1, 0);
                Assert(job.TryBeginWrite(), "the approach can already have moved the player");
                h.Tick(2, 40);
                Assert(h.Captures == 1 && h.Commands.IsActionInFlight, "a running approach cannot be rejected");
                if (stop == "blocked" || stop == "timeout") job.PathStopReason = stop;
                else WorldActionExecutor.InvokeArkPassage(job, Blank<EventObject>(), stop, () => calls++);
                job.Complete(false, false, "untrusted detail", "ARK_PASSAGE_NOT_REACHED", 409);
                h.Tick(3, 60);
                var receipt = h.Receipt();
                var v = receipt.verification;
                CommandResultDto stored;
                Assert(h.HttpStatus == 409 && calls == 0 && probes == 0 && h.Captures == 2 &&
                    receipt.status == CommandStatus.Rejected && receipt.executionStage == ExecutionStage.NotStarted &&
                    receipt.errorCode == "ARK_PASSAGE_NOT_REACHED" && !v.accepted && !v.executed && !v.effectObserved &&
                    v.lifecyclePhase == "ARK_PASSAGE_NOT_INVOKED" && v.diffSummary.Contains("invoked=false walkStop=" + stop) &&
                    v.diffSummary.Contains("candidate=false") && !v.diffSummary.Contains("untrusted") &&
                    h.History.TryGet(h.Request.commandId, out stored) && stored.status == receipt.status,
                    "a stopped approach rejects immediately and durably: " + stop);
            }
        }
    }

    private static void TestArkPassageSuspendedWalk()
    {
        foreach (string stop in new[] { "timeout", "interrupted", "takeover", "takeoverBeforeMove" })
        {
            int stops = 0, calls = 0;
            var job = new WorldActionExecutor.LocomotionJob(10000) { Passage = ArkPassage.BedroomExit };
            job.StopFrameWalk = () => stops++;
            using (var h = new WorldFrameHarness("field_interact_object",
                before => WorldActionExecutor.WorldTriggerResult.WithLocomotion(before, job), ArkPassageFrame(21, "ark")))
            {
                h.Tick(1, 0);
                if (stop != "takeoverBeforeMove") Assert(job.TryBeginWrite(), "the walk began before physics stopped");
                if (stop.StartsWith("takeover")) h.Commands.HumanControlRequested = () => true;
                if (stop == "interrupted") h.World.StopFrameSettlement();
                else h.Tick(2, stop == "timeout" ? 15000 : 40);
                var receipt = h.Receipt();
                WorldActionExecutor.InvokeArkPassage(job, Blank<EventObject>(), null, () => calls++);
                Assert(stops == 1 && calls == 0 && job.CancelRequested, "no late native dispatch after cancelling a suspended walk");
                if (stop == "takeoverBeforeMove") AssertControlRejection(receipt, h.Request);
                else if (stop == "takeover")
                    Assert(h.HttpStatus == 504 && receipt.status == CommandStatus.OutcomeUnknown &&
                        receipt.executionStage == ExecutionStage.SideEffectPossible && !receipt.retryable &&
                        receipt.verification.lifecyclePhase == "HUMAN_CONTROL", "the approach already started");
                else
                    Assert(receipt.status == CommandStatus.Rejected && receipt.executionStage == ExecutionStage.NotStarted &&
                        receipt.verification.diffSummary.Contains("invoked=false walkStop=" + stop), "preserve deadline evidence");
            }
        }
    }

    private static void TestNearbyPassageNotInvoked()
    {
        var job = new WorldActionExecutor.LocomotionJob(10000) { Passage = ArkPassage.HallEntrance };
        using (var h = new WorldFrameHarness("overworld_interact_nearby", before =>
            WorldActionExecutor.PendingArkPassage(before, job,
                (after, deadline) => { throw new Exception("unexpected probe"); }).SettleOnLegacyPath(),
            ArkPassageFrame(21, "ark")))
        {
            h.Tick(1, 0);
            job.PathStopReason = "blocked";
            job.Complete(false, false, "blocked", "ARK_PASSAGE_NOT_REACHED", 409);
            Assert(SpinWait.SpinUntil(() => h.Dispatcher.PendingCount == 1, 2000), "refresh after the stopped walk");
            h.Dispatcher.Drain();
            var receipt = h.Receipt();
            Assert(receipt.status == CommandStatus.Rejected && receipt.executionStage == ExecutionStage.NotStarted &&
                !receipt.verification.executed && receipt.verification.diffSummary.Contains("walkStop=blocked"),
                "nearby and indexed passage commands agree about a missed native call");
        }
    }

    private static void TestArkPassageDispatchBoundary()
    {
        foreach (bool throws in new[] { false, true })
        {
            var job = new WorldActionExecutor.LocomotionJob(10000) { Passage = ArkPassage.BedroomExit };
            var target = Blank<EventObject>();
            int calls = 0;
            bool marked = false;
            WorldActionExecutor.InvokeArkPassage(job, target, null, () =>
            {
                marked = !job.PassageNotInvoked && ReferenceEquals(job.TriggeredEvent, target);
                calls++;
                if (throws) throw new InvalidOperationException("native details");
            });
            Assert(calls == 1 && marked && !job.PassageNotInvoked &&
                job.PathStopReason == (throws ? "native_exception" : "reached"), "mark the actual call even if it throws");
            job.Complete(true, false, null);
            int probes = 0;
            using (var h = new WorldFrameHarness("field_interact_object", before =>
            {
                var stable = new HandoffStability(1, before.sequence);
                return WorldActionExecutor.PendingArkPassage(before, job, (after, deadline) =>
                {
                    probes++;
                    return WorldActionExecutor.SettleArkPassage(job.Passage, stable, false, null, Vector3.zero, 2, 22, deadline);
                });
            }, ArkPassageFrame(21, "ark")))
            {
                h.Tick(1, 0);
                h.Tick(2, 20);
                h.Tick(3, 30000);
                var receipt = h.Receipt();
                Assert(receipt.status == CommandStatus.OutcomeUnknown && receipt.executionStage == ExecutionStage.SideEffectPossible &&
                    receipt.verification.executed && !receipt.verification.effectObserved &&
                    receipt.verification.lifecyclePhase == "ARK_PASSAGE_UNVERIFIED" && probes == (throws ? 0 : 2) &&
                    (!throws || receipt.verification.diffSummary.Contains("invoked=true walkStop=native_exception")) &&
                    !receipt.verification.diffSummary.Contains("native details"),
                    "an unverified native call cannot become a clean rejection");
            }
        }
    }

    private static void TestArkBedroomDoor()
    {
        var before = ArkPassageFrame(21, "ark");
        before.ark.inLucyRoom = true;
        before.ark.area = "bedroom";
        var after = ArkPassageFrame(22, "ark");
        after.ark.area = "exterior";
        var party = before.party.Select(p => p.key).ToList();
        var stability = new HandoffStability(40, before.sequence);
        var owner = new object();
        Assert(WorldActionExecutor.ArkPassageDestination(ArkPassage.BedroomExit, before, after, party, before.lucySkills),
            "same Field scene can reach a different Ark area");
        Assert(!WorldActionExecutor.SettleArkPassage(ArkPassage.BedroomExit, stability, true, owner, Vector3.zero, 41, 22, false).done,
            "one observation does not settle a door");
        Assert(!WorldActionExecutor.SettleArkPassage(ArkPassage.BedroomExit, stability, true, owner, Vector3.zero, 41, 23, false).done,
            "two readings of the same frame are insufficient");
        Assert(WorldActionExecutor.SettleArkPassage(ArkPassage.BedroomExit, stability, true, owner, Vector3.zero, 42, 23, false).evidenceType
            == "ARK_BEDROOM_EXIT_SETTLED", "two distinct clear frames settle the passage");
        Assert(!WorldActionExecutor.ArkPassageDestination(ArkPassage.HallEntrance, before, after, party, before.lucySkills),
            "still in the exterior after attempting to enter the hall");
        after.ark.area = "departure_hall";
        Assert(WorldActionExecutor.ArkPassageDestination(ArkPassage.HallEntrance, before, after, party, before.lucySkills),
            "the gate reaches the hall before the portal action");
        after.ark.area = "bedroom";
        after.ark.inLucyRoom = true;
        Assert(!WorldActionExecutor.ArkPassageDestination(ArkPassage.BedroomExit, before, after, party, before.lucySkills),
            "a fresh hash in the source room is insufficient");
        var blocked = WorldActionExecutor.SettleArkPassage(ArkPassage.BedroomExit, stability, false, owner, Vector3.zero, 43, 24, true);
        Assert(blocked.status == CommandStatus.OutcomeUnknown && blocked.errorCode == "ACTION_EVIDENCE_UNVERIFIED"
            && !blocked.effectObserved, "blocked or faded destination fails closed");
    }

    private static void TestArkExpedition()
    {
        var before = ArkPassageFrame(21, "ark");
        var after = ArkPassageFrame(22, "overworld");
        after.runMeta.gameStarted = true;
        after.runMeta.stageKey = "Stage1_1";
        after.overworld = new OverworldMapDto { mapReady = true, stageKey = "Stage1_1", playerX = 0, playerY = 1 };
        var party = before.party.Select(p => p.key).ToList();
        Func<bool> verified = () => WorldActionExecutor.ArkPassageDestination(
            ArkPassage.ExpeditionPortal, before, after, party, before.lucySkills);
        Assert(WorldActionExecutor.ArkPartyPrepared(before) && verified(), "Stage1_1 arrival includes startup and the confirmed party");
        var stable = new HandoffStability(40, before.sequence);
        var owner = new object();
        WorldActionExecutor.SettleArkPassage(ArkPassage.ExpeditionPortal, stable, verified(), owner, Vector3.zero, 41, 22, false);
        var entered = WorldActionExecutor.SettleArkPassage(ArkPassage.ExpeditionPortal, stable, verified(), owner, Vector3.zero, 42, 23, false);
        Assert(entered.ok && entered.evidenceType == "ARK_STAGE_1_1_ENTERED" && entered.retryPolicy == "DO_NOT_RETRY_SAME_INTENT",
            "expedition settlement is irreversible");
        after.overworld.movementLocked = true;
        Assert(!verified(), "loading or locked player is unverified");
        after.overworld.movementLocked = false;
        after.overworld.stageKey = "Stage1_2";
        Assert(!verified(), "wrong stage");
        after.overworld.stageKey = "Stage1_1";
        after.lucySkills.Clear();
        Assert(!verified(), "missing starter skill");
        after.lucySkills.AddRange(before.lucySkills);
        after.party.RemoveAt(1);
        Assert(!verified(), "missing party member");
        after.party.Add(before.party[1]);
        after.sessionId = "other";
        Assert(!verified(), "wrong session");
    }

    private static void TestParkArrivalReward()
    {
        var before = FrameSnapshot("overworld", 5, 3);
        before.overworld.stageKey = "Stage2_Camp";
        before.runMeta = new RunMetaDto { stageNum = 3, stageKey = "Stage2_Camp", gameStarted = true };
        before.party.Add(new PartyMemberDto { key = "Mement" });
        var after = FrameSnapshot("reward", 3, 7);
        before.activeSaveSlot = new ActiveSaveSlotDto { index = 2, slotName = "Save3" };
        after.activeSaveSlot = new ActiveSaveSlotDto { index = 2, slotName = "Save3" };
        after.sequence = before.sequence + 1;
        after.unitySceneName = "Field";
        after.runMeta = new RunMetaDto { stageNum = 3, stageKey = "Stage2_2", gameStarted = true };
        after.party.Add(new PartyMemberDto { key = "Mement" });
        var map = after.overworld;
        map.stageKey = "Stage2_2";
        map.visibleTiles.Add(new VisibleTileDto { x = 3, y = 7 });
        map.arrivalFocusBound = map.movementLocked = true;
        map.mapReady = false;
        map.gates = new Dictionary<string, bool> { { "camera_settled", true } };
        map.failedGates = new List<string> { "no_interruption", "no_movement_lock" };
        var soul = new WorldItemDto { key = "Soul", stackCount = 2 };
        after.rewardDetail = new RewardStateDto { itemCount = 1, items = new List<WorldItemDto> { soul } };
        var claim = new WorldActionDto { commandType = "reward_claim_all" };
        after.availableWorldActions.Add(claim);
        Func<bool> arrived = () => WorldActionExecutor.EvaluateWalkTransition(
            before, after, true, false, false, false, true, "R31 #133").ok;
        Assert(arrived(), "The new field can hand off to an actionable soul reward.");
        after.activeSaveSlot.index = 1;
        Assert(!arrived(), "Different save slot");
        after.activeSaveSlot.index = 2;
        map.arrivalFocusBound = false;
        Assert(!arrived(), "Foreign input owner");
        map.arrivalFocusBound = true;
        claim.enabled = false;
        Assert(!arrived(), "Claim not published");
        claim.enabled = true;
        after.rewardDetail.cancelConfirmOpen = true;
        Assert(!arrived(), "Cancellation overlay");
        after.rewardDetail.cancelConfirmOpen = false;
        soul.key = "Gold";
        Assert(!arrived(), "Unrelated reward");
        soul.key = "Soul";
        map.failedGates.Add("fade_invisible");
        Assert(!arrived(), "Transition still fading");
        map.failedGates.Remove("fade_invisible");
        after.party[0].key = "Other";
        Assert(!arrived(), "Party changed");
        after.party[0].key = "Mement";
        after.sequence = before.sequence;
        Assert(!arrived(), "Stale snapshot");
    }

    private static void TestStageModalArrival()
    {
        var before = ArkPassageFrame(989, "ark");
        before.party[0].key = "Hein";
        before.party[1].key = "Sizz";
        var after = ArkPassageFrame(1184, "modal_popup");
        after.party = before.party.Select(p => new PartyMemberDto { key = p.key }).ToList();
        after.runMeta = new RunMetaDto { stageKey = "Stage1_1", gameStarted = true };
        after.overworld = new OverworldMapDto { stageKey = "Stage1_1", playerX = 4, playerY = 5, movementLocked = true,
            arrivalFocusBound = true, movementLockSource = "UnlockWindow(Clone)", failedGates = new List<string> { "no_movement_lock" },
            gates = new Dictionary<string,bool> { { "camera_settled", true } } };
        after.overworld.visibleTiles.Add(new VisibleTileDto { x = 3, y = 5 });
        after.activeUiType = "UnlockWindow";
        after.fallbackButtons = new List<SelectButtonOptionDto> { new SelectButtonOptionDto { index = 0, interactable = true } };
        after.availableWorldActions.Add(new WorldActionDto { commandType = "ui_click_button",
            payload = new Dictionary<string,object> { { "optionIndex", 0 } } });
        after.availableWorldActions.Add(new WorldActionDto { commandType = "world_cancel_ui" });
        var party = before.party.Select(p => p.key).ToList();
        Func<bool> portal = () => WorldActionExecutor.ArkPassageDestination(ArkPassage.ExpeditionPortal, before, after, party, before.lucySkills);
        Assert(portal(), "0010 target map and actionable UnlockWindow are ready for handoff");
        after.fallbackButtons[0].interactable = false;
        Assert(!portal(), "a published generic dismiss alone is insufficient");
        after.eventOutcomeWindowInstanceId = 10;
        Assert(portal(), "native UnlockWindow.Delete remains a bound confirmation");
        after.eventOutcomeWindowInstanceId = null;
        after.fallbackButtons[0].interactable = true;
        after.activeUiType = "TutorialObject";
        Assert(portal(), "foreground tutorial has its own published button");
        after.overworld.arrivalFocusBound = false;
        Assert(!portal(), "a foreign movement stop cannot be waived by a tutorial");
        after.overworld.arrivalFocusBound = true;
        after.overworld.visibleTiles.Clear();
        Assert(!portal(), "coordinates and a stage name without map proof are insufficient");
        after.overworld.visibleTiles.Add(new VisibleTileDto { x = 3, y = 5 });
        after.activeUiType = "UnlockWindow";
        after.sceneMode = "field_loading";
        Assert(!portal(), "loading with stale map and popup");
        after.sceneMode = "modal_popup";
        after.overworld.stageKey = null;
        Assert(!portal(), "popup before leaving Ark");
        after.overworld.stageKey = "Stage1_1";
        after.party[1].key = "wrong";
        Assert(!portal(), "different party at the target");
        after.party[1].key = "Sizz";
        before.sceneMode = "overworld";
        before.runMeta.stageNum = after.runMeta.stageNum = 1;
        before.overworld = new OverworldMapDto { stageKey = "Stage_Camp" };
        after.runMeta.stageKey = after.overworld.stageKey = "Stage1_2";
        Assert(WorldActionExecutor.CampExitFieldReady(before, after), "camp exit with unlock");
        after.sceneMode = "dialogue";
        after.activeUiType = "DialogueUI";
        after.dialogue = new DialogueStateDto();
        after.overworld.failedGates.Add("no_interruption");
        after.availableWorldActions.Clear();
        after.availableWorldActions.Add(new WorldActionDto { commandType = "dialogue_advance" });
        Assert(WorldActionExecutor.CampExitFieldReady(before, after), "camp exit with dialogue");
        before.overworld.stageKey = "Stage1_1";
        after.runMeta.stageKey = after.overworld.stageKey = "Stage_Camp";
        Assert(WorldActionExecutor.StageArrived(before, after, WorldActionExecutor.FieldAdvanceDestination("Stage1_1", 1), 1),
            "overworld advance with dialogue on the target camp");
        after.overworld.failedGates.Add("fade_invisible");
        Assert(!WorldActionExecutor.StageArrived(before, after, "Stage_Camp", 1), "transition fade blocks arrival");
    }

    private static void TestPreRunCharacterDetails()
    {
        var data = Blank<GameDataEditor.GDECharacterData>();
        var role = Blank<GameDataEditor.GDECharRoleData>();
        foreach (var row in new[] {
            new[] { GameDataEditor.GDEItemKeys.CharRole_Role_DPS, "Attack" },
            new[] { GameDataEditor.GDEItemKeys.CharRole_Role_Support, "Support" },
            new[] { GameDataEditor.GDEItemKeys.CharRole_Role_Tank, "Defense" } })
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            role.GetType().GetField("_key", flags).SetValue(role, row[0]);
            data.GetType().GetField("_Role", flags).SetValue(data, role);
            data.GetType().GetField("_PassiveName", flags).SetValue(data, "<b>Passive</b>");
            data.GetType().GetField("_SelectInfo", flags).SetValue(data, "Public summary");
            var unlocked = WorldStateReader.ReadPreRunCharacter(3, data, false, true);
            Assert(unlocked.role == row[1] && unlocked.passiveName == "Passive" && unlocked.summary == "Public summary"
                && unlocked.selected && unlocked.index == 3, "role and native preview copy");
        }
        var locked = WorldStateReader.ReadPreRunCharacter(4, data, true, false);
        Assert(locked.locked && locked.role == null && locked.passiveName == null && locked.summary == null,
            "locked portrait does not expose preview details");
    }

    private static void TestArkPassageEligibilityParity()
    {
        var frame = ArkPassageFrame(21, "ark");
        frame.ark = new ArkStateDto { area = "bedroom", inLucyRoom = true };
        frame.runMeta = new RunMetaDto();
        frame.party = new List<PartyMemberDto>
        {
            new PartyMemberDto { key = "Hein" }, new PartyMemberDto { key = "Priest" }
        };
        frame.lucySkills = new List<string> { "S_Lucy_0" };

        foreach (var passage in new[] { ArkPassage.BedroomExit, ArkPassage.HallEntrance, ArkPassage.ExpeditionPortal })
        {
            string reason = WorldActionExecutor.ArkPassageBlockReason(frame, passage, false, true);
            var action = WorldStateReader.MakeFieldObjectAction(0, "Passage", "", reason);
            Assert(reason == "ARK_PASSAGE_NOT_READY" && !action.enabled && action.blockedReason == reason,
                passage + ": a visible passage must be disabled when the field is blocked");

            reason = WorldActionExecutor.ArkPassageBlockReason(frame, passage, true, false);
            action = WorldStateReader.MakeFieldObjectAction(0, "Passage", "", reason);
            Assert(reason == "ARK_PASSAGE_BINDING_UNVERIFIED" && !action.enabled && action.blockedReason == reason,
                passage + ": a route without a verified native binding must be disabled");

            reason = WorldActionExecutor.ArkPassageBlockReason(frame, passage, true, true);
            action = WorldStateReader.MakeFieldObjectAction(0, "Passage", "", reason);
            Assert(reason == null && action.enabled && action.blockedReason == null,
                passage + ": a clear field with a verified native route must publish an enabled action");
        }

        frame.lucySkills.Clear();
        Assert(WorldActionExecutor.ArkPassageBlockReason(frame, ArkPassage.BedroomExit, true, true) == null,
            "Leaving Lucy's bedroom is available before party preparation");
        Assert(WorldActionExecutor.ArkPassageBlockReason(frame, ArkPassage.HallEntrance, true, true) == null
            && WorldActionExecutor.ArkPassageBlockReason(frame, ArkPassage.ExpeditionPortal, true, true) == "ARK_PARTY_NOT_PREPARED",
            "Only the expedition portal requires the confirmed party and starter skill");
        var room = new ArkStateDto { area = "bedroom", inLucyRoom = true, hasGameStartDoor = true };
        Assert(!WorldStateReader.AtDeparturePortal(room), "Bedroom must not open selection");
        room.inLucyRoom = false;
        room.area = "exterior";
        Assert(!WorldStateReader.AtDeparturePortal(room), "Outdoor route must lead to the hall");
        room.area = "departure_hall";
        Assert(WorldStateReader.AtDeparturePortal(room), "Hall with active door opens selection");
        room.hasGameStartDoor = false;
        Assert(!WorldStateReader.AtDeparturePortal(room), "Inactive portal during transition");
    }

    private static void TestStarterSkillReader()
    {
        Assert(WorldStateReader.ReadStarterSkillDescription("Draw.<Hard>Lose 1 HP.</Hard> Then act.", false)
            == "Draw. Then act.", "The normal-difficulty description must omit hard-only text");
        Assert(WorldStateReader.ReadStarterSkillDescription("Draw.<Hard>Lose 1 HP.", true)
            == "Draw.Lose 1 HP.", "Hard difficulty retains the native description text");
        Assert(WorldStateReader.ReadStarterSkillOption(" ", true, "stale tooltip", "0") == null,
            "hidden or empty row cannot export a skill");
        var selected = WorldStateReader.ReadStarterSkillOption("<b>Starting skill</b>", true, "<i>Tooltip text</i>", " 1 ");
        Assert(selected.name == "Starting skill" && selected.selected && selected.description == "Tooltip text" && selected.costText == "1",
            "rendered card and tooltip projection");
        var option = WorldStateReader.ReadStarterSkillOption("Another option", false, null, null);
        Assert(option.name == "Another option" && !option.selected && option.description == null && option.costText == null,
            "an unopened tooltip supplies no guessed fields");
    }

    private sealed class WorldFrameHarness : IDisposable
    {
        internal readonly CommandHistoryStore History = new CommandHistoryStore(null);
        internal readonly CommandExecutor Commands;
        internal readonly MainThreadDispatcher Dispatcher = new MainThreadDispatcher();
        internal readonly WorldActionExecutor World;
        internal readonly CommandRequest Request;
        internal readonly CancellationTokenSource Client = new CancellationTokenSource();
        internal WorldSnapshotDto Snapshot = FrameSnapshot("overworld");
        internal CommandResultDto Result;
        internal Exception Error;
        internal int Captures, Triggers, TerminalWrites, HttpStatus;
        private long now;
        private readonly Thread http;

        internal WorldFrameHarness(string command, Func<WorldSnapshotDto, WorldActionExecutor.WorldTriggerResult> trigger,
            WorldSnapshotDto snapshot = null, WorldActionExecutor.INativeLevelUpPrimitives levelUp = null,
            WorldActionDto published = null, WorldActionExecutor.INativeRoutePrimitives route = null,
            int settleBudgetMs = 0, Func<WorldSnapshotDto> capture = null, Func<bool> grant = null,
            int timeoutMs = 15000, int faultGraceMs = 4000)
        {
            if (snapshot != null) Snapshot = snapshot;
            Request = new CommandRequest { protocolVersion = BridgeProtocol.ProtocolVersion, commandId = "frame-run",
                commandType = command, payload = new CommandPayload { x = 3, y = 4 }, timeoutMs = timeoutMs,
                CheckGrant = grant };
            if (published != null)
            {
                Request.payload = StateSerializer.DeserializeObject<CommandPayload>(StateSerializer.SerializeObject(published.payload));
                Request.expectedStateHash = Snapshot.stateHash;
            }
            World = new WorldActionExecutor(Dispatcher, () => { Captures++; return capture == null ? Snapshot : capture(); }, null,
                levelUpPrimitives: levelUp, routePrimitives: route, settleMaxWaitMs: settleBudgetMs,
                frameClock: () => Interlocked.Read(ref now),
                frameTrigger: trigger == null ? (Func<CommandRequest, WorldSnapshotDto, WorldActionExecutor.WorldTriggerResult>)null :
                    (_, before) => { Triggers++; return trigger(before); });
            World.FrameFaultGraceMs = faultGraceMs;
            Commands = new CommandExecutor(Dispatcher, null, null, null, History, (ms, frames) => null, null, worldExecutor: World);
            History.BeforeMemoryUpsertHook = (_, terminal) => { if (terminal) TerminalWrites++; };
            http = new Thread(() =>
            {
                try { Result = Commands.Execute(Request, Client.Token, out HttpStatus); }
                catch (Exception ex) { Error = ex; }
            }) { IsBackground = true };
            http.Start();
            Assert(SpinWait.SpinUntil(() => World.HasQueuedFrameSettlement, 3000), "the request entered the frame queue");
        }

        internal void Tick(int frame, long milliseconds)
        {
            Interlocked.Exchange(ref now, milliseconds);
            World.StepFrameSettlement(frame);
        }

        internal CommandResultDto WaitForReceipt()
        {
            Assert(http.Join(3000) && Error == null && Result != null, "the HTTP owner stored its receipt");
            Assert(TerminalWrites == 1, "only one terminal registration");
            return Result;
        }

        internal CommandResultDto Receipt()
        {
            var result = WaitForReceipt();
            Assert(SpinWait.SpinUntil(() => !Commands.IsActionInFlight, 3000), "the write lease is released");
            return result;
        }

        public void Dispose()
        {
            World.StopFrameSettlement();
            http.Join(3000);
            Client.Dispose();
        }
    }

    private static void TestTempSaveResumeToMasterSd()
    {
        foreach (var key in new[] { "MasterMap", "MasterMap2", "MasterMap3" })
        {
            var title = FrameSnapshot("keep_playing");
            var field = FrameSnapshot("overworld");
            field.sequence = title.sequence + 1;
            field.unitySceneName = "Field";
            field.decisionReadiness = "READY";
            field.overworld = new OverworldMapDto
            {
                stageKey = key, fieldMapInstance = 31, mapReady = true, worldX = 36.38f, worldY = 2.94f
            };
            Assert(!WorldActionExecutor.ExpeditionFieldReady(field), "the SD fixture has no hex position");
            bool saveBound = false;
            using (var h = new WorldFrameHarness("keep_playing_continue",
                before => WorldActionExecutor.VerifyTempSaveResume(before, key, () => saveBound), title))
            {
                h.Tick(1, 0);
                h.Snapshot = FrameSnapshot("title");
                h.Tick(2, 30);
                h.Snapshot = field;
                field.sceneMode = "field_loading";
                h.Tick(3, 2100);
                field.sceneMode = "overworld";
                field.overworld.mapReady = false;
                h.Tick(4, 2130);
                field.overworld.mapReady = true;
                h.Tick(5, 2160);
                Assert(h.Result == null, "the wrong save cannot settle even on a ready SD map");
                saveBound = true;
                h.Tick(6, 2190);
                var receipt = h.Receipt();
                Assert(h.HttpStatus == 200 && h.Triggers == 1 &&
                    receipt.verification.evidenceType == "TEMP_SAVE_RESUMED", "the bound SD save settles on the next frame");
            }

            field.overworld.stageKey = key == "MasterMap" ? "MasterMap2" : "MasterMap";
            var deadline = WorldActionExecutor.VerifyTempSaveResume(title, key, () => true)
                .customSettleEvaluator(field, true);
            Assert(deadline.status == CommandStatus.OutcomeUnknown && deadline.errorCode == "STARTUP_TRANSITION_UNVERIFIED",
                "an unexpected SD map fails closed at the deadline");
        }
    }

    private static void TestDialogueToggle()
    {
        var before = FrameSnapshot("dialogue");
        before.sequence = 2344;
        before.dialogue = new DialogueStateDto { skipActive = false, lineRevision = 226 };
        var next = FrameSnapshot("dialogue");
        next.sequence = 2365;
        next.dialogue = new DialogueStateDto { skipActive = false, lineRevision = 228 };
        var enable = WorldActionExecutor.VerifyDialogueToggle(before, true, true);
        var shortLived = enable.customSettleEvaluator(next, false);
        Assert(shortLived.evidenceType == "DIALOGUE_SKIP_VERIFIED" &&
            shortLived.provenFacts.Contains("dialogue_fast_forward_enabled_at_dispatch") &&
            shortLived.provenFacts.Contains("dialogue_fast_forward_disabled"),
            "the call flipped the toggle even if a story boundary cleared it again");
        next.dialogue.skipActive = true;
        Assert(enable.customSettleEvaluator(next, false).provenFacts.Contains("dialogue_fast_forward_enabled") &&
            !shortLived.provenFacts.Contains("dialogue_fast_forward_enabled"), "the observed state is per receipt");
        Assert(WorldActionExecutor.VerifyDialogueToggle(before, true, false).customSettleEvaluator(next, true)
            .status == CommandStatus.OutcomeUnknown, "unrelated progress without the toggle is insufficient");
        Assert(enable.customSettleEvaluator(before, true).status == CommandStatus.OutcomeUnknown,
            "a fresh observation is required");
        next.sessionId = "other";
        Assert(enable.customSettleEvaluator(next, true).status == CommandStatus.OutcomeUnknown,
            "a different session cannot settle the command");
        next.sessionId = before.sessionId;
        next.dialogue = null;
        Assert(WorldActionExecutor.VerifyDialogueToggle(before, false, true).customSettleEvaluator(next, false)
            .provenFacts.Contains("dialogue_not_in_foreground_after_dispatch"), "do not claim a closed window still has a toggle");
    }

    private static void TestResumePostMasterStory()
    {
        var title = FrameSnapshot("keep_playing");
        var story = FrameSnapshot("dialogue");
        story.overworld = null;
        story.sequence = title.sequence + 1;
        story.unitySceneName = "Field";
        story.decisionReadiness = "READY";
        story.dialogue = new DialogueStateDto { text = "……" };
        bool saved = false, owner = false;
        using (var h = new WorldFrameHarness("keep_playing_continue",
            before => WorldActionExecutor.VerifyTempSaveResume(before, EndgameTrueEndingActions.AfterMasterKey,
                () => saved, () => owner), title))
        {
            h.Tick(1, 0);
            h.Snapshot = story;
            h.Tick(2, 10);
            saved = true;
            h.Tick(3, 20);
            owner = true;
            saved = false;
            h.Tick(4, 30);
            saved = true;
            story.dialogue.text = null;
            h.Tick(5, 40);
            story.dialogue.text = "……";
            story.dialogue.isChoice = true;
            h.Tick(6, 50);
            story.dialogue.isChoice = false;
            story.sessionId = "other";
            h.Tick(7, 60);
            Assert(h.Result == null, "foreign and unrendered dialogue cannot confirm the resume");
            story.sessionId = title.sessionId;
            h.Tick(8, 70);
            Assert(h.Receipt().verification.evidenceType == "TEMP_SAVE_RESUMED" && h.Triggers == 1,
                "the restored story is playable without a hex map");
        }
        foreach (var key in new[] { "MasterMap2", "Stage4", "", null })
            Assert(WorldActionExecutor.VerifyTempSaveResume(title, key, () => true, () => true)
                .customSettleEvaluator(story, true).status == CommandStatus.OutcomeUnknown,
                "a different stage must not accept the story shortcut");
    }

    private static void TestHopeEastDoorContact()
    {
        Assert(WorldActionExecutor.HopeDoorDirection(2, 2.5f, 3.5f) == "W" &&
            WorldActionExecutor.HopeDoorDirection(4, 2.5f, 3.5f) == "S" &&
            WorldActionExecutor.HopeDoorDirection(3.09f, 2.5f, 3.5f) == "D",
            "guide the player to the actual trigger lane");
        Assert(WorldActionExecutor.HopeDoorReached(true, true, true), "native selection at actual overlap can cross");
        Assert(!WorldActionExecutor.HopeDoorReached(false, true, true) &&
            !WorldActionExecutor.HopeDoorReached(true, false, true) &&
            !WorldActionExecutor.HopeDoorReached(true, true, false), "proximity, another collider and stale contact cannot cross");
        Assert(WorldActionExecutor.DirectionalWalkNoMovementReason("BLOCKED_BY_WALL", true, true, 0f) == "BLOCKED_BY_WALL" &&
            WorldActionExecutor.DirectionalWalkNoMovementReason("ARK_PASSAGE_BLOCKED", true, true, 0f) == "ARK_PASSAGE_BLOCKED",
            "the ordinary wall and locked passage outcomes are retained");
    }

    private static void TestTeleportTileWalkOnly()
    {
        var snapshot = FrameSnapshot("overworld", 8, 9);
        var tile = new VisibleTileDto
        {
            x = 8, y = 7, tileType = "TeleportTile", walkable = true, reachable = true,
            distance = 2, hasInteractable = true
        };
        snapshot.overworld.visibleTiles.Add(tile);
        WorldStateReader.PopulateOverworldTileActions(snapshot);
        Assert(snapshot.availableWorldActions.Count == 1 &&
            snapshot.availableWorldActions[0].commandType == "overworld_move_tile",
            "an unopened teleport tile offers only walking even with a native EventObject");

        var stale = WorldStateReader.MakeAction("overworld_interact_tile", "Walk & Interact (8,7) TeleportTile",
            null, new Dictionary<string, object> { { "x", 8 }, { "y", 7 } });
        using (var h = new WorldFrameHarness(stale.commandType, null, snapshot, published: stale))
        {
            h.Tick(1, 1);
            var receipt = h.Receipt();
            Assert(h.HttpStatus == 409 && receipt.status == CommandStatus.Rejected &&
                receipt.errorCode == "TELEPORT_TILE_REQUIRES_WALK" &&
                receipt.executionStage == ExecutionStage.Validating && h.Captures == 1,
                "expected rejection before locomotion or modal settlement: " + h.HttpStatus + " " +
                receipt.status + " " + receipt.errorCode + " " + receipt.executionStage + " " + receipt.message);
        }

        tile.open = tile.isTeleportTile = true;
        snapshot.availableWorldActions.Clear();
        WorldStateReader.PopulateOverworldTileActions(snapshot);
        Assert(snapshot.availableWorldActions.Count == 2 &&
            snapshot.availableWorldActions.Exists(a => a.commandType == "overworld_teleport_tile") &&
            snapshot.availableWorldActions.Exists(a => a.commandType == "overworld_move_tile"),
            "an opened teleport tile still offers both native fast-travel and walking");
    }

    private static void TestFrameCampExit(string command, bool loading,
        string campStage = "Stage_Camp", string destination = "Stage1_2")
    {
        var camp = FrameSnapshot("overworld");
        camp.unitySceneName = "Field";
        camp.party.Add(new PartyMemberDto { key = "Hein" });
        camp.overworld.stageKey = campStage;
        camp.runMeta = new RunMetaDto { stageNum = campStage == "Stage3_Camp" ? 5 : 1 };
        camp.overworld.mapReady = true;
        var job = new WorldActionExecutor.LocomotionJob(3000);
        using (var h = new WorldFrameHarness(command, before =>
        {
            var trigger = WorldActionExecutor.WorldTriggerResult.WithLocomotion(before, job);
            trigger.frameSignal = () => before.sequence + job.PathDistance;
            trigger.customSettleEvaluator = (latest, deadline) => WorldActionExecutor.EvaluateWalkTransition(
                before, latest, true, false, false, false, deadline, "native camp walk");
            return trigger;
        }, camp))
        {
            h.Tick(1, 0);
            job.Complete(true, true, "camp walk");
            var after = FrameSnapshot(loading ? "field_loading" : "overworld", 3, 5);
            after.sequence = camp.sequence + 1;
            after.unitySceneName = "Field";
            after.runMeta = new RunMetaDto { stageNum = camp.runMeta.stageNum, gameStarted = true, stageKey = destination };
            after.party.Add(new PartyMemberDto { key = "Hein" });
            after.overworld.stageKey = destination;
            after.overworld.mapReady = !loading;
            h.Snapshot = after;
            h.Tick(2, 20);
            if (loading)
            {
                Assert(h.Result == null && h.Commands.IsActionInFlight && h.Captures == 2,
                    "a stage key during loading must leave the walk pending");
                after.sceneMode = "overworld";
                job.PathDistance = 1;
                h.Tick(3, 40);
                Assert(h.Result == null && h.Commands.IsActionInFlight && h.Captures == 3,
                    "a snapshot with coordinates still needs a ready map");
                after.overworld.mapReady = true;
                job.PathDistance = 2;
                h.Tick(4, 60);
            }
            var receipt = h.Receipt();
            Assert(receipt.ok && h.Triggers == 1 && receipt.verification.evidenceType == "LOCOMOTION_CAMP_EXIT_ADVANCED" &&
                receipt.worldSnapshot.overworld.stageKey == destination, "walk must settle on the ready destination");
        }
    }

    private static void TestClearedBossWalkSettlement()
    {
        var before = FrameSnapshot("overworld", 12, 10);
        before.overworld.stageKey = "Stage1_2";
        before.party.Add(new PartyMemberDto { key = "Hein" });
        before.runMeta = new RunMetaDto { bossClear = true, stageNum = 1 };
        var after = FrameSnapshot("overworld", 13, 9);
        after.sequence = before.sequence + 1;
        after.overworld.stageKey = before.overworld.stageKey;
        Func<bool, bool, WorldActionExecutor.CustomSettleDecision> evaluate = (sameField, deadline) =>
            WorldActionExecutor.EvaluateWalkTransition(before, after, true, sameField, true, false, deadline, "walk");

        Assert(evaluate(true, false) == null && evaluate(true, true) == null,
            "an unlocked original field must fall through to path settlement");
        Assert(WorldActionExecutor.EvaluatePathMove(after, true, true, 13, 9,
            "BLOCKED_BY_COLLISION", 3.64f, "walk", false).httpStatusCode == 409,
            "a stable collision at the entrance edge is a retryable short stop");

        after.overworld.movementLocked = true;
        Assert(!evaluate(true, false).done, "a movement lock must preserve transition settlement");
        after.overworld.movementLocked = false;
        after.sceneMode = "field_loading";
        Assert(!evaluate(true, false).done && !evaluate(false, false).done,
            "loading must stay pending before and after the map changes");
        after.sceneMode = "overworld";
        Assert(evaluate(false, true).status == CommandStatus.OutcomeUnknown,
            "a changed field without a verified destination must remain unknown");

        after.party.Add(new PartyMemberDto { key = "Hein" });
        after.overworld.mapReady = true;
        after.runMeta = new RunMetaDto { stageNum = 2, gameStarted = true, stageKey = "Stage_Camp" };
        after.unitySceneName = "Field";
        after.overworld.stageKey = "Stage_Camp";
        Assert(evaluate(false, false).evidenceType == "LOCOMOTION_BOSS_EXIT_ADVANCED",
            "the expected stage increment on the new field confirms advancement");
    }

    private static void TestCampExitDialogue()
    {
        var before = FrameSnapshot("overworld");
        before.overworld.stageKey = "Stage4_Camp";
        var after = FrameSnapshot("dialogue");
        after.sequence = before.sequence + 1;
        after.dialogue = new DialogueStateDto();
        after.overworld.stageKey = before.overworld.stageKey;
        Func<bool, bool, WorldActionExecutor.CustomSettleDecision> evaluate = (sameRun, bound) =>
            WorldActionExecutor.EvaluateWalkTransition(before, after, sameRun, true, false, bound, false, "walk");
        Assert(evaluate(true, false) == null && evaluate(false, true) == null,
            "an unrelated dialogue or save cannot prove the camp exit");
        Assert(evaluate(true, true).evidenceType == "LOCOMOTION_CAMP_EXIT_ADVANCED",
            "a bound camp exit cutscene is sufficient");
    }

    private static void TestCampFacilityFrameRouting()
    {
        var camp = FrameSnapshot("camp");
        camp.camp = new CampStateDto();
        camp.camp.availableFacilities.AddRange(new[] { "heal_or_camp_item", "recruit_party",
            "enforce_skill", "anvil", "friendship", "leave_camp" });
        CampActions.PublishFacilities(camp);
        Assert(!string.IsNullOrEmpty(camp.camp.friendshipNotice) &&
            camp.availableWorldActions.All(a => a.commandType != "camp_friendship"), "Visible profile facility only.");
        Assert(camp.availableWorldActions.Any(a => a.commandType == "camp_leave" && a.label == "Close Campfire Menu"),
            "Closing the campfire is separate from moving to another stage.");
        foreach (var action in camp.availableWorldActions)
        {
            using (var h = new WorldFrameHarness(action.commandType, start => WorldActionExecutor.VerifyTransition(
                start, "facility", "FACILITY_OPENED", "FACILITY_UNVERIFIED", "REVERSIBLE",
                "REOBSERVE_AND_DECIDE", latest => latest.sequence > start.sequence), camp, published: action))
            {
                Assert(action.enabled, action.label + " must be selectable in the facility panel");
                h.Tick(1, 0);
                var after = FrameSnapshot("camp");
                after.sequence = camp.sequence + 1;
                h.Snapshot = after;
                h.Tick(2, 50);
                Assert(h.Receipt().ok && h.Captures == 2 && h.Triggers == 1,
                    action.commandType + " must settle once on Unity's frame queue");
            }
        }
    }

    private static void TestWorldTileRouteParity()
    {
        foreach (string name in new[] { "Start", "DemoEvent_Start", "Road", "DebugRoad", "LightTile",
            "Monster", "BattleTile", "CurseTile" })
        {
            var before = FrameSnapshot("overworld");
            before.overworld.visibleTiles.Add(new VisibleTileDto { x = 3, y = 4, tileType = name,
                reachable = true, walkable = true, hasInteractable = true });
            WorldStateReader.PopulateOverworldTileActions(before);
            Assert(before.availableWorldActions.Single().commandType == "overworld_move_tile", name + " must be walk-only");
            var stale = WorldStateReader.MakeAction("overworld_interact_tile", name, "",
                new Dictionary<string, object> { { "x", 3 }, { "y", 4 } });
            using (var h = new WorldFrameHarness(stale.commandType, null, before, published: stale))
            {
                h.Tick(1, 0);
                Assert(h.Receipt().errorCode == "TILE_REQUIRES_WALK" && h.HttpStatus == 409,
                    name + " cannot reach the native interaction path");
            }
        }

        foreach (string name in new[] { "Store", "Event", "ItemEvent", "BlockEvent", "HiddenWall", "HiddenDoor", "MiniBoss" })
        {
            var before = FrameSnapshot("overworld");
            before.overworld.visibleTiles.Add(new VisibleTileDto { x = 3, y = 4, tileType = name,
                reachable = true, hasInteractable = name != "MiniBoss", isBossTile = name == "MiniBoss" });
            WorldStateReader.PopulateOverworldTileActions(before);
            Assert(before.availableWorldActions.Single().commandType == "overworld_interact_tile",
                name + " must retain its interaction route when revealed and reachable");
        }
        var hidden = new TileTypes.HiddenWall();
        Assert(!WorldStateReader.IsWalkableTile(hidden), "an undiscovered or intact wall is solid");
        hidden.IsUnlocked = true;
        Assert(WorldStateReader.IsWalkableTile(hidden), "native HiddenWallOpen removed the colliders");
    }

    private static WorldSnapshotDto FrameSnapshot(string scene, int x = 1, int y = 4)
    {
        return new WorldSnapshotDto { sceneMode = scene, stateHash = "frame-world", sessionId = "frame-session",
            overworld = new OverworldMapDto { playerX = x, playerY = y } };
    }

    private sealed class PassiveUnlockLevelUp : WorldActionExecutor.INativeLevelUpPrimitives
    {
        internal readonly FakeLevelUpPrimitives Native = new FakeLevelUpPrimitives { NeverOpenSelectSkill = true };
        internal int SoulCost = 1;
        public bool IsInBattle() { return Native.IsInBattle(); }
        public bool IsCharStatActive() { return Native.IsCharStatActive(); }
        public bool IsFieldEffectQueueReady() { return Native.IsFieldEffectQueueReady(); }

        public WorldActionExecutor.SkillSelectModalObservation InspectSkillSelectionModal()
        {
            return Native.InspectSkillSelectionModal();
        }

        public bool TryResolveTarget(int? index, out WorldActionExecutor.LevelUpTargetSnapshot target,
            out string code, out string message)
        {
            return Native.TryResolveTarget(index, out target, out code, out message);
        }

        public WorldActionExecutor.NativeLevelUpExecOutcome InvokeNativeUpgradeRaw(WorldActionExecutor.LevelUpTargetSnapshot target)
        {
            var outcome = Native.InvokeNativeUpgradeRaw(target);
            outcome.afterSoul = target.currentSoul - SoulCost;
            outcome.passiveUnlockModalOpen = true;
            outcome.passiveUnlockInstanceId = 12;
            Native.UnrelatedModalOpen = true;
            Native.UnrelatedModalType = "PassiveUnlock";
            return outcome;
        }

        public Action<List<string>> CaptureSkillAutoTrim(int index)
        {
            return Native.CaptureSkillAutoTrim(index);
        }

        public bool TryReadCharacterSkills(int index, out int count, out List<string> keys)
        {
            return Native.TryReadCharacterSkills(index, out count, out keys);
        }

        public bool TryExecuteWorldSelectSkillRaw(WorldSnapshotDto before, CommandPayload payload,
            out string key, out int status, out string code, out string message)
        {
            return Native.TryExecuteWorldSelectSkillRaw(before, payload, out key, out status, out code, out message);
        }
    }

    private static void TestFrameUpgradePassiveUnlock(bool samePopup, bool exactCost)
    {
        var levelUp = new PassiveUnlockLevelUp { SoulCost = exactCost ? 1 : 2 };
        using (var h = new WorldFrameHarness("char_stat_level_up", null, FrameSnapshot("char_stat"), levelUp))
        {
            h.Tick(1, 0);
            var popup = FrameSnapshot("char_stat");
            WorldStateReader.PublishPassiveUnlock(popup, samePopup ? 12 : 99, new PassiveUnlockDto { passiveName = "Visible passive" });
            h.Snapshot = popup;
            h.Tick(2, 16);
            if (!samePopup) h.Tick(3, 1500);
            var receipt = h.Receipt();
            Assert(levelUp.Native.NativeUpgradeCallCount == 1 && levelUp.Native.Party[0].Level == 2 &&
                levelUp.Native.Soul == 2 && levelUp.Native.Party[0].InputSoul == 1, "exactly one native upgrade");
            if (!exactCost)
                Assert(receipt.status == CommandStatus.OutcomeUnknown && receipt.errorCode == "UPGRADE_POSTCONDITION_MISMATCH",
                    "popup cannot certify a wrong charge");
            else if (!samePopup)
                Assert(receipt.status == CommandStatus.OutcomeUnknown && receipt.errorCode == "UPGRADE_SKILL_SELECT_PENDING",
                    "a foreign PassiveUnlock cannot certify the upgrade");
            else
                Assert(h.HttpStatus == 200 && receipt.status == CommandStatus.SucceededAwaitingModalChoice &&
                    receipt.modalType == "PassiveUnlock" && receipt.worldSnapshot == popup &&
                    h.World.PendingUpgradePhase == "UPGRADE_PASSIVE_UNLOCK_PENDING" && h.World.PendingUpgradeExpectedChoices == 1,
                    "the attributed popup is actionable before the queued skill selection");
        }
    }

    private static void TestBoundPassiveUnlockDismissal(string resumedScene, bool foreignPopup, bool validResume)
    {
        var levelUp = new PassiveUnlockLevelUp();
        var sheet = FrameSnapshot("char_stat");
        sheet.charStatGeneration = 7;
        using (var h = new WorldFrameHarness("char_stat_level_up", null, sheet, levelUp))
        {
            h.Tick(1, 0);
            var popupA = FrameSnapshot("char_stat");
            WorldStateReader.PublishPassiveUnlock(popupA, 12, new PassiveUnlockDto { passiveName = "Visible passive" });
            popupA.stateHash = WorldStateReader.ComputeWorldStateHash(popupA);
            h.Snapshot = popupA;
            h.Tick(2, 16);
            Assert(h.Receipt().ok && h.World.PendingUpgradePhase == "UPGRADE_PASSIVE_UNLOCK_PENDING",
                "popup A is bound to the upgrade");
            var active = popupA;
            if (foreignPopup)
            {
                active = FrameSnapshot("char_stat");
                WorldStateReader.PublishPassiveUnlock(active, 99, popupA.passiveUnlock);
                active.stateHash = WorldStateReader.ComputeWorldStateHash(active);
                Assert(active.stateHash != popupA.stateHash && WorldStateReader.IsValidStateHash(active.stateHash),
                    "popup B has its own fresh state hash");
            }
            int dismissals = 0;
            var trigger = h.World.DismissPassiveUnlock(active, active.passiveUnlockInstanceId,
                () => dismissals++, () => dismissals == 1);
            if (foreignPopup)
            {
                Assert(!trigger.triggered && trigger.errorCode == "UPGRADE_PASSIVE_UNLOCK_MISMATCH" &&
                    dismissals == 0 && h.World.PendingUpgradePhase == "UPGRADE_PASSIVE_UNLOCK_PENDING",
                    "the fresh hash for B cannot dismiss it on behalf of A or advance A");
                return;
            }

            var restored = FrameSnapshot(resumedScene);
            restored.charStatGeneration = validResume ? 7 : 8;
            if (resumedScene == "select_skill")
            {
                levelUp.Native.UnrelatedModalOpen = false;
                levelUp.Native.NeverOpenSelectSkill = false;
                levelUp.Native.InspectSkillSelectionModal();
                if (!validResume) levelUp.Native.ActiveModalBoundNativeHandle = new object();
            }
            restored.stateHash = WorldStateReader.ComputeWorldStateHash(restored);
            Assert(trigger.triggered && dismissals == 1, "the bound popup is dismissed exactly once");
            var result = trigger.customSettleEvaluator(restored, true);
            string phase = validResume ? (resumedScene == "char_stat" ? "UPGRADE_TRIGGERED" : "UPGRADE_READY") :
                "UPGRADE_PASSIVE_UNLOCK_PENDING";
            Assert(result.ok == validResume && h.World.PendingUpgradePhase == phase,
                "only the original CharStat generation or bound skill modal can resume the upgrade");
        }
    }

    private static void TestFrameDismissPassiveUnlock(string resumedScene)
    {
        var popup = FrameSnapshot("char_stat");
        WorldStateReader.PublishPassiveUnlock(popup, 12, new PassiveUnlockDto { passiveName = "Visible passive" });
        Assert(popup.nonCombatActionsSupported && popup.availableWorldActions.Single().commandType == "world_cancel_ui",
            "the popup publishes the existing dismiss action");
        bool nativeClosed = false;
        using (var h = new WorldFrameHarness("world_cancel_ui", before =>
            WorldActionExecutor.VerifyPassiveUnlockDismissal(before, () => nativeClosed,
                latest => latest.sceneMode == resumedScene), popup))
        {
            h.Tick(1, 0);
            nativeClosed = true;
            h.Tick(2, 16);
            h.Snapshot = FrameSnapshot(resumedScene);
            h.Tick(3, 32);
            var receipt = h.Receipt();
            Assert(h.HttpStatus == 200 && receipt.verification.evidenceType == "PASSIVE_UNLOCK_DISMISSED" &&
                receipt.worldSnapshot.sceneMode == resumedScene && h.Captures == 3,
                "dismissal waits for a restored screen on a later frame");
        }
    }

    private static void TestFrameEventOpening(string command, bool wrongOwner)
    {
        bool bound = false;
        var chooser = FrameSnapshot("field_event_select");
        chooser.fieldEventSelect = new FieldEventSelectDto();
        chooser.fieldEventSelect.options.Add(new FieldEventOptionDto { index = 0, eventKey = "run3-event" });
        using (var h = new WorldFrameHarness(command, before =>
        {
            var trigger = WorldActionExecutor.WorldTriggerResult.PendingEvaluation(before, "run3 receipt 17",
                (latest, deadline) => WorldActionExecutor.EvaluateBoundEventOpening(latest,
                    bound, false, false, false, false, deadline, "run3 receipt 17"));
            trigger.frameSignal = () => bound ? (object)"bound-chooser" : null;
            return trigger;
        }))
        {
            h.Tick(1, 3000);
            h.Tick(1, 3001);
            h.Tick(2, 6100);
            Assert(h.Triggers == 1 && h.Captures == 1 && h.Commands.IsActionInFlight,
                "queue delay and one long frame cause one native trigger and no idle snapshots");
            h.Snapshot = chooser;
            bound = !wrongOwner;
            h.Tick(3, 6200);
            if (wrongOwner)
            {
                Assert(h.Commands.IsActionInFlight && h.Captures == 1, "an unrelated chooser does not settle the bound event");
                h.Tick(4, 15000);
                Assert(h.Receipt().errorCode == "OUTCOME_UNKNOWN" && h.HttpStatus == 504, "deadline fails closed");
            }
            else
            {
                var receipt = h.Receipt();
                Assert(receipt.ok && receipt.verification.evidenceType == "LOCOMOTION_FIELD_EVENT_CHOOSER_OPENED",
                    "the FieldEventSelect chooser is verified for either entry point");
                Assert(receipt.verification.diffSummary.Contains("enqueueMs=3000") &&
                    receipt.verification.diffSummary.Contains("frameCount=3") &&
                    receipt.verification.diffSummary.Contains("captureCount=2"), "one advance per rendered frame with timing");
            }
        }
    }

    private static void TestEmptyJarOption()
    {
        var jar = new RE_BigJar();
        var empty = new List<ItemBase> { null };
        string blocked = FieldItemEventActions.InputBlockedReason(jar, 0, empty);
        Assert(blocked == "EVENT_ITEM_REQUIRED", "the jar requires an item in native slot zero");
        Assert(FieldItemEventActions.InputBlockedReason(jar, 0, new List<ItemBase>()) ==
            "EVENT_ITEM_SLOT_UNAVAILABLE", "an uninitialized list cannot be indexed by the native callback");
        Assert(FieldItemEventActions.InputBlockedReason(jar, 0, new List<ItemBase> { new Item_Equip() }) ==
            "EVENT_ITEM_INELIGIBLE", "equipment cannot be fed to the jar");
        foreach (ItemBase item in new ItemBase[] { new Item_Potions(), new Item_Passive(),
            new ItemBase { itemkey = GameDataEditor.GDEItemKeys.Item_Misc_Item_Key } })
            Assert(FieldItemEventActions.InputBlockedReason(jar, 0, new List<ItemBase> { item }) == null,
                "the native jar accepts potions, relics and keys");

        var before = FrameSnapshot("event");
        before.activeEvent = new ActiveEventDto { canLeave = true };
        var option = WorldStateReader.MakeEventOption(0, "Insert item", null, true, null, blocked);
        before.activeEvent.optionDetails.Add(option);
        WorldStateReader.PopulateEventActions(before);
        var choose = before.availableWorldActions.Find(action => action.commandType == "event_choose");
        Assert(!option.enabled && !choose.enabled && choose.blockedReason == blocked,
            "the clickable native button is published as blocked");
        Assert(before.availableWorldActions.Exists(action => action.commandType == "event_close" && action.enabled),
            "leaving remains available");

        // Use the actual request validation path. It must complete without touching Unity.
        using (var h = new WorldFrameHarness("event_choose", null, before, published: choose))
        {
            h.Tick(1, 0);
            var receipt = h.Receipt();
            Assert(h.HttpStatus == 409 && receipt.status == CommandStatus.Rejected &&
                receipt.errorCode == blocked && h.Captures == 1, "reject before looking up or invoking the native button: " +
                h.HttpStatus + " " + receipt.status + " " + receipt.errorCode + " " + receipt.message);
        }
    }

    private static void TestEquipPreSwapListeners()
    {
        var sword = Blank<Item_Equip>();
        var ring = Blank<Item_Equip>();
        var owner = Blank<EItem.Ilya_Sword_0>();
        sword.ItemScript = owner;
        var slots = new List<ItemBase> { sword, null };
        IP_EquipItem sole;
        Assert(EquipIteratorObservation.CountListeners(slots, ring, out sole) == 1 &&
            ReferenceEquals(sole, owner), "Replacing the sword must observe its outgoing listener");
        var observation = EquipIteratorObservation.ForDispatch(3, ring, slots);
        Assert(observation != null, "The incoming ring does not own the outgoing sword callback");
        var routine = owner.ItemEquip(ring);
        observation.Record(owner, routine, 0, true);
        slots[0] = ring;
        observation.SealDispatch();
        observation.Record(owner, routine, 1, false);
        Assert(observation.StatusFor(3, ring) == WorldActionExecutor.AsyncEffectStatus.Completed &&
            observation.StatusFor(3, sword) == WorldActionExecutor.AsyncEffectStatus.UnobservableHandle,
            "Bind completion to the incoming ring even after removing the listener from the slot");
        Assert(EquipIteratorObservation.CountListeners(slots, sword, out sole) == 1 &&
            ReferenceEquals(sole, owner) && EquipIteratorObservation.ForDispatch(3, sword, slots) != null,
            "An incoming sword is counted once before installation");
        slots[1] = sword;
        Assert(EquipIteratorObservation.CountListeners(slots, sword, out sole) == 2 && sole == null &&
            EquipIteratorObservation.ForDispatch(3, sword, slots) == null,
            "Even duplicate listener references are two native dispatches");
        slots[1] = null;
        Assert(EquipIteratorObservation.CountListeners(slots, null, out sole) == 0 && sole == null,
            "No listener must keep the synchronous path");
    }

    private static void TestEquipIteratorBoundCompletion()
    {
        object item = new object(), owner = new object(), routine = new object();
        var observation = new EquipIteratorObservation(3, item, owner);
        observation.Record(new object(), routine, 0, true);
        Assert(observation.StatusFor(3, item) == WorldActionExecutor.AsyncEffectStatus.UnobservableHandle,
            "Another listener cannot start an equip witness");
        observation.Record(owner, routine, 0, true);
        observation.SealDispatch();
        observation.Record(owner, new object(), 1, false);
        Assert(observation.StatusFor(3, item) == WorldActionExecutor.AsyncEffectStatus.Pending,
            "An unrelated coroutine ending cannot confirm the listener");
        observation.Record(owner, routine, 1, false);
        Assert(observation.StatusFor(3, item) == WorldActionExecutor.AsyncEffectStatus.Completed &&
            observation.StatusFor(2, item) == WorldActionExecutor.AsyncEffectStatus.UnobservableHandle &&
            observation.StatusFor(3, new object()) == WorldActionExecutor.AsyncEffectStatus.UnobservableHandle,
            "Completion belongs to the same character, item and iterator only");
        foreach (int state in new[] { -1, 0, 2 })
        {
            var stale = new EquipIteratorObservation(3, item, owner);
            stale.Record(owner, routine, 0, true);
            stale.SealDispatch();
            stale.Record(owner, routine, state, false);
            Assert(stale.StatusFor(3, item) == WorldActionExecutor.AsyncEffectStatus.Faulted,
                "A disposed or mismatched resume must not clear the equipment lock");
        }
    }

    private static void TestOvenBoundReward()
    {
        var oven = new RE_GoldenOven();
        var items = new List<ItemBase> { null };
        Assert(!WorldStateReader.EventOwnsReward(oven, items), "An empty window is not oven delivery");
        items.Add(Blank<ItemBase>());
        Assert(WorldStateReader.EventOwnsReward(oven, items), "An oven preview must not hide the real reward");
        string bread = GameDataEditor.GDEItemKeys.Item_Consume_Bread;
        string golden = GameDataEditor.GDEItemKeys.Item_Consume_GoldenBread;
        Assert(WorldActionExecutor.OvenDeliveryMatches(true, 4, 1, golden, 1) &&
            WorldActionExecutor.OvenDeliveryMatches(false, 4, 4, bread, 2), "Both oven options have exact results");
        Assert(!WorldActionExecutor.OvenDeliveryMatches(true, 4, 4, golden, 1) &&
            !WorldActionExecutor.OvenDeliveryMatches(true, 4, 1, bread, 1) &&
            !WorldActionExecutor.OvenDeliveryMatches(true, 4, 1, golden, 2) &&
            !WorldActionExecutor.OvenDeliveryMatches(false, 4, 1, bread, 2),
            "Do not infer delivery from a changed event description, wrong cost, reward type or stack");
    }

    private static void TestFountainRewardOverEvent()
    {
        var fountain = new RE_FountainOblivion();
        var items = new List<ItemBase> { null };
        Assert(!WorldStateReader.EventOwnsReward(fountain, null) &&
            !WorldStateReader.EventOwnsReward(fountain, items), "No reward before the fountain has populated its panel");
        items.Add(new Item_Passive());
        Assert(WorldStateReader.EventOwnsReward(fountain, items), "A chosen relic must cover the completed fountain");
        Assert(!WorldStateReader.EventOwnsReward(new RE_Casinoroulette(), items),
            "An unrelated event must not acquire priority from the fountain exception");
        Assert(WorldStateReader.EventOwnsReward(new RE_KeyVending(), null), "Preserve vending result behavior");
    }

    private static void TestStagedItemEventOptions()
    {
        var empty = new List<ItemBase> { null };
        foreach (var script in new RandomEventBaseScript[] { new RE_BigJar(), new RE_Midas(), new RE_BlackSmith(),
            new RE_MagicShow(), new RE_Holygrail(), new RE_Devilsbeacon(), new RE_EnchantingTable(),
            new RE_Invertedcross(), new RE_TimeVault() })
        {
            Assert(FieldItemEventActions.InputBlockedReason(script, 0, empty) == "EVENT_ITEM_REQUIRED",
                script.GetType().Name + " requires the shared empty-slot check");
            Assert(FieldItemEventActions.InputBlockedReason(script, 4, empty) == null,
                script.GetType().Name + " has no fifth staged-item option");
        }
        Assert(FieldItemEventActions.InputBlockedReason(new RE_MagicShow(), 3, empty) == "EVENT_ITEM_REQUIRED",
            "the fourth Magic Show option also consumes a staged item");
        Assert(FieldItemEventActions.InputBlockedReason(new RE_Holygrail(), 1, empty) == "EVENT_ITEM_REQUIRED",
            "the second Holy Grail option also consumes a staged item");
        Assert(FieldItemEventActions.InputBlockedReason(new RE_EatingKnowledge(), 1, empty) == "EVENT_ITEM_REQUIRED" &&
            FieldItemEventActions.InputBlockedReason(new RE_EatingKnowledge(), 0, empty) == null,
            "only the learning route in Eating Knowledge requires a staged scroll");
        Assert(FieldItemEventActions.InputBlockedReason(new RE_GoldenOven(), 0, empty) == null,
            "the oven slot is a preview");
    }

    private static void TestLockedEventEquipment()
    {
        var grail = new RE_Holygrail();
        var item = new Item_Equip
        {
            MyData = Blank<GameDataEditor.GDEItem_EquipData>(),
            ItemClassNum = 2,
            _Isidentify = true,
            Curse = new EquipCurse { Name = "Curse" }
        };
        Assert(FieldItemEventActions.CanStageItem(grail, item, false) &&
            !FieldItemEventActions.CanStageItem(grail, item, true),
            "CanStage must veto the native UnChangeable bit even when the grail otherwise accepts the equipment");
    }

    private static void TestEquipmentEventIdentification()
    {
        var grail = new RE_Holygrail();
        var table = new RE_EnchantingTable();
        var item = new Item_Equip
        {
            MyData = Blank<GameDataEditor.GDEItem_EquipData>(),
            ItemClassNum = 3,
            Enchant = new ItemEnchant { Name = "Hidden modifier" }
        };
        var staged = new List<ItemBase> { item };
        foreach (bool cursedEnchant in new[] { false, true })
        {
            item.Enchant.CurseEnchant = cursedEnchant;
            item._Isidentify = false;
            Assert(FieldItemEventActions.CanStageItem(grail, item, false) &&
                FieldItemEventActions.CanStageItem(table, item, false) &&
                FieldItemEventActions.InputBlockedReason(grail, 0, staged) == null &&
                FieldItemEventActions.InputBlockedReason(grail, 1, staged) == null &&
                FieldItemEventActions.InputBlockedReason(table, 0, staged) == null && !item._Isidentify,
                "stage and both native button preflights must hide the modifier without changing identification");

            item._Isidentify = true;
            Assert(FieldItemEventActions.CanStageItem(grail, item, false) == cursedEnchant &&
                FieldItemEventActions.CanStageItem(table, item, false) == !cursedEnchant &&
                FieldItemEventActions.InputBlockedReason(grail, 0, staged) ==
                    (cursedEnchant ? null : "EVENT_ITEM_INELIGIBLE") &&
                FieldItemEventActions.InputBlockedReason(table, 0, staged) ==
                    (cursedEnchant ? "EVENT_ITEM_INELIGIBLE" : null),
                "identified equipment follows the distinct native checks");
        }

        item.Enchant.CurseEnchant = false;
        item.Curse.Name = "Curse";
        Assert(FieldItemEventActions.InputBlockedReason(grail, 1, staged) == null &&
            FieldItemEventActions.InputBlockedReason(table, 0, staged) == null,
            "a base curse qualifies for the grail and is allowed by the table");
        item._Isidentify = false;
        item.ItemClassNum = 4;
        Assert(FieldItemEventActions.InputBlockedReason(grail, 0, staged) == "EVENT_ITEM_INELIGIBLE",
            "visible equipment grade still applies before identification");
        item.ItemClassNum = 2;
        item.Enchant.Name = item.Curse.Name = null;
        Assert(FieldItemEventActions.InputBlockedReason(grail, 0, staged) == "EVENT_ITEM_INELIGIBLE",
            "plain equipment is visible even with the stored flag unset");
    }

    private static void TestFrameEquipmentEventOutcome(bool applied)
    {
        var before = FrameSnapshot("event");
        before.activeEvent = new ActiveEventDto { description = "Choose an option" };
        int clicks = 0;
        bool bound = false;
        using (var h = new WorldFrameHarness("event_choose", start => WorldActionExecutor.TriggerEquipmentEventOption(
            start, 0, () => clicks++, latest => bound && applied && latest.sceneMode == "event",
            () => bound && !applied ? "Native option left the item unchanged." : null), before))
        {
            h.Tick(1, 0);
            var after = FrameSnapshot("event");
            after.stateHash = before.stateHash;
            after.sequence = before.sequence + 1;
            after.activeEvent = before.activeEvent;
            h.Snapshot = after;
            h.Tick(2, 20);
            Assert(clicks == 1 && h.Result == null, "an unchanged frame alone cannot settle the option");
            bound = true;
            h.Tick(3, 40);
            var receipt = h.Receipt();
            Assert(clicks == 1 && receipt.verification.executed, "the native click executes exactly once");
            if (applied)
                Assert(h.HttpStatus == 200 && receipt.ok && receipt.verification.effectObserved &&
                    receipt.verification.evidenceType == "EVENT_OPTION_APPLIED",
                    "bound equipment mutation settles even if public text and slot display have yet to change");
            else
                Assert(h.HttpStatus == 409 && receipt.status == CommandStatus.Failed &&
                    receipt.errorCode == "EVENT_ITEM_INELIGIBLE" && !receipt.verification.effectObserved &&
                    receipt.verification.evidenceType == "EVENT_OPTION_NO_EFFECT",
                    "a verified native refusal is a completed failure without an applied effect");
        }
    }

    private static void TestFrameEventOutcome(string scene)
    {
        var before = FrameSnapshot("event");
        before.activeEvent = new ActiveEventDto { description = "Choose an option" };
        before.activeEvent.optionDetails.Add(WorldStateReader.MakeEventOption(0, "Apply", null, true, null, null));
        var loading = FrameSnapshot("field_loading");
        loading.sequence = 1;
        var after = FrameSnapshot(scene == "party_target" ? "event" : scene);
        after.sequence = 2;
        after.stateHash = "event-outcome";
        after.overworld.mapReady = true;
        if (scene == "dialogue") after.dialogue = new DialogueStateDto();
        if (scene == "reward") after.activeReward = new List<WorldItemDto> { new WorldItemDto() };
        if (scene == "store") after.activeStore = new List<WorldItemDto> { new WorldItemDto() };
        if (scene == "select_item")
        {
            after.selectItem = new SelectItemStateDto();
            after.selectItem.items.Add(new WorldItemDto());
        }
        if (scene == "select_skill")
        {
            after.selectSkill = new ModalSelectionDto();
            after.selectSkill.options.Add(new ModalOptionDto());
        }
        if (scene == "event")
        {
            after.activeEvent = new ActiveEventDto { description = before.activeEvent.description };
            after.activeEvent.optionDetails.Add(WorldStateReader.MakeEventOption(0, "Next", null, true, null, null));
        }

        if (scene == "party_target")
        {
            after.activeEvent = new ActiveEventDto { description = before.activeEvent.description, selectingPartyTarget = true };
            after.activeEvent.optionDetails.Add(WorldStateReader.MakeEventOption(0, "Choose investigator", null, true, null, null));
        }

        bool open = true;
        int clicks = 0;
        using (var h = new WorldFrameHarness("event_choose", start => WorldActionExecutor.TriggerEventOption(
            start, 0, () => clicks++, () => open, () => true), before))
        {
            h.Tick(1, 0);
            h.Snapshot = loading;
            open = false;
            h.Tick(2, 20);
            Assert(h.Result == null && h.Commands.IsActionInFlight, "loading or a hidden button is not event closure");
            h.Snapshot = after;
            open = scene != "overworld";
            h.Tick(3, 4000);
            var receipt = h.Receipt();
            Assert(receipt.ok && clicks == 1 && receipt.verification.evidenceType == "EVENT_OPTION_APPLIED",
                scene + " is a supported event outcome");
        }
    }

    private static void TestEventWindowOutcome(Type windowType, string scene)
    {
        var before = FrameSnapshot("event");
        before.activeEvent = new ActiveEventDto { description = "Choose an option" };
        before.activeEvent.optionDetails.Add(WorldStateReader.MakeEventOption(0, "Apply", null, true, null, null));
        WorldStateReader.PopulateEventActions(before);
        int clicks = 0;
        using (var h = new WorldFrameHarness("event_choose", start => WorldActionExecutor.TriggerEventOption(
            start, 0, () => clicks++, () => true, () => true, new HashSet<int> { 21 }), before,
            published: before.availableWorldActions.Find(action => action.commandType == "event_choose")))
        {
            h.Tick(1, 0);
            var after = FrameSnapshot(scene);
            after.sequence = before.sequence + 1;
            WorldStateReader.PublishEventOutcomeWindow(after, windowType, 22, false);
            after.stateHash = WorldStateReader.ComputeWorldStateHash(after);
            h.Snapshot = after;
            h.Tick(2, 40);
            Assert(h.Result == null && h.Commands.IsActionInFlight && after.activeUiType == null,
                "a window without visible content does not settle");
            var genericPopup = FrameSnapshot("modal_popup");
            genericPopup.activeUiType = "PassiveUnlock";
            genericPopup.sequence = after.sequence;
            h.Snapshot = genericPopup;
            h.Tick(3, 60);
            Assert(h.Result == null && h.Commands.IsActionInFlight, "an unrelated popup does not settle");
            h.Snapshot = after;
            WorldStateReader.PublishEventOutcomeWindow(after, windowType, 21, true);
            after.stateHash = WorldStateReader.ComputeWorldStateHash(after);
            h.Tick(4, 80);
            Assert(h.Result == null && h.Commands.IsActionInFlight, "an already present window does not settle");

            WorldStateReader.PublishEventOutcomeWindow(after, windowType, 22, true);
            after.stateHash = WorldStateReader.ComputeWorldStateHash(after);
            h.Tick(5, 14000);
            var receipt = h.Receipt();
            Assert(receipt.ok && clicks == 1 && receipt.verification.evidenceType == "EVENT_OPTION_APPLIED" &&
                receipt.verification.provenFacts.Contains("event_window_opened:" + windowType.Name) &&
                receipt.worldSnapshot.sceneMode == scene && receipt.worldSnapshot.activeUiType == windowType.Name,
                "a new visible native window settles even with the old event still open");
            if (scene == "enforce_complete" || scene == "modal_popup")
                Assert(WorldStateReader.IsPopupSnapshot(after, windowType.Name), "the visible popup still supports dismissal");
        }
    }

    private static void TestFrameRandomEvent(bool leave, bool noOp = false)
    {
        var before = FrameSnapshot("event");
        before.activeEvent = new ActiveEventDto { canLeave = true, description = "Before option" };
        before.activeEvent.optionDetails.Add(WorldStateReader.MakeEventOption(0, "Apply", null, true, null, null));
        WorldStateReader.PopulateEventActions(before);
        string command = leave ? "event_close" : "event_choose";
        var action = before.availableWorldActions.Find(entry => entry.commandType == command);
        bool eventOpen = true;
        int nativeCalls = 0;
        Action invoke = () => nativeCalls++;
        using (var h = new WorldFrameHarness(command, snapshot => leave
            ? WorldActionExecutor.TriggerEventClose(snapshot, invoke, () => eventOpen)
            : WorldActionExecutor.TriggerEventOption(snapshot, 0, invoke, () => eventOpen, () => true),
            before, published: action))
        {
            h.Tick(1, 0);
            h.Tick(2, 20);
            Assert(nativeCalls == 1 && h.Captures == 2 && h.Result == null,
                "trigger once, then wait on an unchanged frame");

            if (!noOp)
            {
                eventOpen = !leave;
                var after = FrameSnapshot(leave ? "overworld" : "event");
                after.sequence = before.sequence + 1;
                after.stateHash = "after-event";
                if (!leave) after.activeEvent = new ActiveEventDto { description = "Option applied" };
                h.Snapshot = after;
            }
            h.Tick(3, noOp ? 15000 : 40);
            var receipt = h.Receipt();
            Assert(nativeCalls == 1 && h.Captures == 3 &&
                receipt.verification.diffSummary.Contains("frameCount=3"), "no HTTP polling or repeat click");
            if (noOp)
                Assert(receipt.status == CommandStatus.OutcomeUnknown &&
                    receipt.errorCode == "EVENT_CHOICE_UNVERIFIED" && !receipt.verification.effectObserved &&
                    receipt.verification.retryPolicy == "DO_NOT_RETRY_SAME_INTENT", "a native no-op expires cleanly");
            else
                Assert(h.HttpStatus == 200 && receipt.status == CommandStatus.Succeeded &&
                    receipt.verification.effectObserved && receipt.verification.evidenceType ==
                    (leave ? "EVENT_CLOSED" : "EVENT_OPTION_APPLIED"), "a later frame verifies the event transition");
        }
    }

    private static void TestBossExitStop(bool sameTile, bool moving)
    {
        var job = new WorldActionExecutor.LocomotionJob(4200);
        int x = sameTile ? 13 : 12, y = sameTile ? 8 : 7;
        var start = FrameSnapshot("overworld", sameTile ? x : 11, sameTile ? y : 6);
        start.overworld.stageKey = sameTile ? "Stage2_2" : "Stage1_2";
        var position = Vector2.zero;
        bool door = false;
        job.ReadStoppedGrid = () => WorldActionExecutor.ObserveStoppedGrid(ref job.PathStoppedAt, position, x, y, door);
        using (var h = new WorldFrameHarness("overworld_move_tile", before =>
        {
            var trigger = WorldActionExecutor.WorldTriggerResult.WithLocomotion(before, job);
            trigger.frameSignal = () => door;
            trigger.customSettleEvaluator = (after, deadline) =>
                WorldActionExecutor.EvaluateBossExitAvailable(before, after, door, job.Detail);
            return trigger;
        }, start))
        {
            h.Request.payload.x = x;
            h.Request.payload.y = y;
            h.Tick(1, 10);
            job.PathStopReason = sameTile ? "BLOCKED_BY_COLLISION" : "WALK_SEGMENT_TIMEOUT";
            job.PathStoppedAt = position;
            job.Complete(true, false, "walk");
            h.Snapshot = FrameSnapshot("overworld", x, y);
            h.Snapshot.sequence = 2;
            h.Snapshot.overworld.stageKey = start.overworld.stageKey;
            h.Tick(2, 100);
            position.x += 0.03f;
            door = true;
            h.Tick(3, 300);
            h.Tick(4, 310);
            h.Tick(5, 559);
            Assert(h.Commands.IsActionInFlight && h.Captures == 4, "new door sample needs a full stability window");
            if (moving) position.x += 0.02f;
            h.Tick(6, 560);
            if (moving)
            {
                position.x += 0.02f;
                h.Tick(7, 31000);
                Assert(h.Receipt().status == CommandStatus.OutcomeUnknown, "moving at deadline despite door contact");
            }
            else
            {
                var receipt = h.Receipt();
                Assert(receipt.status == CommandStatus.Succeeded && receipt.verification.evidenceType ==
                    "LOCOMOTION_BOSS_EXIT_AVAILABLE" && h.Triggers == 1, "stop at the door without triggering it");
            }
        }
    }

    private static void TestBossExitMissingBaseline()
    {
        var after = FrameSnapshot("overworld", 13, 8);
        after.sequence = 1;
        var before = FrameSnapshot("overworld", 13, 8);
        before.overworld = null;
        Assert(WorldActionExecutor.EvaluateBossExitAvailable(null, after, true, "walk") == null, "missing snapshot");
        Assert(WorldActionExecutor.EvaluateBossExitAvailable(before, after, true, "walk") == null, "missing overworld");
    }

    private static void TestBossExitRejections()
    {
        Vector2? anchor = Vector2.zero;
        Assert(WorldActionExecutor.ObserveStoppedGrid(ref anchor, new Vector2(0.03f, 0), 13, 8, false) == null &&
            anchor.Value.x == 0, "tile alone cannot rebase a stop");
        var before = FrameSnapshot("overworld", 13, 8);
        var after = FrameSnapshot("overworld", 13, 8);
        before.overworld.stageKey = after.overworld.stageKey = "Stage2_2";
        Func<bool, bool> available = door => WorldActionExecutor.EvaluateBossExitAvailable(before, after, door, "walk") != null;
        Assert(!available(true), "stale snapshot");
        after.sequence = 1;
        Assert(!available(false), "same tile without a door");
        after.overworld.movementLocked = true;
        Assert(!available(true), "still locked");
        after.overworld.movementLocked = false;
        after.overworld.fullMapOpen = true;
        Assert(!available(true), "map overlay");
        after.overworld.fullMapOpen = false;
        after.overworld.stageKey = "Stage1_2";
        Assert(!available(true), "foreign stage");
    }

    private static void TestFrameCollision(bool zeroProgress, bool entersBattle = false, bool interact = false)
    {
        var job = new WorldActionExecutor.LocomotionJob(3000, true);
        int x = zeroProgress ? 1 : 2;
        job.ReadStoppedGrid = () => Tuple.Create(x, 4);
        using (var h = new WorldFrameHarness(interact ? "overworld_interact_tile" : "overworld_move_tile", before =>
        {
            var trigger = WorldActionExecutor.WorldTriggerResult.WithLocomotion(before, job);
            trigger.frameSignal = () => Tuple.Create(job.PathStopReason, entersBattle && x == 3);
            trigger.customSettleEvaluator = (after, deadline) => WorldActionExecutor.EvaluatePathMove(after, deadline,
                true, 3, 4, job.PathStopReason, job.PathDistance, job.Detail);
            if (interact)
                trigger.customSettleEvaluator = (after, deadline) => WorldActionExecutor.EvaluateBoundEventOpening(
                    after, false, false, false, false, false, deadline, job.Detail, true);
            return trigger;
        }))
        {
            h.Tick(1, 20);
            h.Tick(2, 4100);
            Assert(h.Captures == 1, "locomotion in flight only reads job state");
            job.PathStopReason = "BLOCKED_BY_COLLISION";
            job.PathDistance = zeroProgress ? 0 : 0.8f;
            job.Complete(!zeroProgress, false, "stopReason=BLOCKED_BY_COLLISION",
                zeroProgress ? "PATH_BLOCKED_BY_COLLISION" : null, zeroProgress ? 409 : 200);
            h.Snapshot = FrameSnapshot("overworld", x);
            h.Snapshot.sequence = 2;
            h.Tick(3, 4110);
            if (entersBattle)
            {
                Assert(h.Result == null, "the stopped grid has not stabilized");
                x = 3;
                h.Snapshot = FrameSnapshot("battle");
                h.Tick(4, 4120);
                var encounter = h.Receipt();
                Assert(h.HttpStatus == 200 && encounter.status == CommandStatus.Succeeded &&
                    encounter.verification.evidenceType == "LOCOMOTION_ENCOUNTER_TRIGGERED",
                    "battle entry settles before the stopped grid stabilizes");
                return;
            }
            h.Tick(4, 4300);
            Assert(h.Captures == 2 && h.Commands.IsActionInFlight, "wait for the stopped grid to stabilize");
            h.Tick(5, 4361);
            var receipt = h.Receipt();
            if (interact)
                Assert(receipt.verification.provenFacts.Contains("target_interaction_not_invoked") &&
                    receipt.verification.provenFacts.Contains("BLOCKED_BY_COLLISION") &&
                    receipt.verification.retryPolicy == "REOBSERVE_AND_DECIDE", "no event dispatched");
            Assert(h.HttpStatus == 409 && h.Captures == 3 && receipt.worldSnapshot.overworld.playerX == x &&
                (zeroProgress ? receipt.errorCode == "PATH_BLOCKED_BY_COLLISION" :
                    receipt.errorCode == "LOCOMOTION_TARGET_NOT_REACHED" &&
                    receipt.verification.evidenceType == "LOCOMOTION_STOPPED_SHORT"), "collision settles at its observed grid");
        }
    }

    private static void TestFrameInventory(bool gift, bool wrongOwner)
    {
        bool consumed = false, bound = false;
        using (var h = new WorldFrameHarness("use_inventory_item", before =>
        {
            var trigger = WorldActionExecutor.WorldTriggerResult.PendingEvaluation(before, "run3 inventory",
                (after, deadline) => gift
                    ? WorldActionExecutor.EvaluateMapInventoryModal(WorldActionExecutor.MapInventoryModal.Gift, false,
                        false, consumed, false, bound, deadline, "pouch")
                    : WorldActionExecutor.EvaluateMapInventoryUse(consumed, true, bound, false, false, false,
                        false, deadline, "skill book"));
            trigger.frameSignal = () => consumed && bound ? (object)"bound inventory window" : null;
            return trigger;
        }))
        {
            h.Tick(1, 150);
            consumed = true;
            h.Tick(2, 3250);
            Assert(h.Captures == 1 && h.Commands.IsActionInFlight, "consumption alone is insufficient");
            bound = !wrongOwner;
            h.Snapshot = FrameSnapshot(gift ? "gift_item" : "select_skill");
            h.Tick(3, wrongOwner ? 15000 : 3400);
            var receipt = h.Receipt();
            Assert(h.Triggers == 1 && h.Captures == 2, "one use and one final snapshot");
            Assert(wrongOwner ? receipt.errorCode == "OUTCOME_UNKNOWN" && !receipt.retryable :
                receipt.ok && receipt.verification.evidenceType ==
                    (gift ? "GIFT_WINDOW_OPENED" : "INVENTORY_SKILL_CHOOSER_OPENED"), "consumption plus a bound foreground window");
        }
    }

    private static void TestFrameInventoryModal(string script, string scroll, bool delayedConsumption,
        bool reward, bool bound, string expectedEvidence)
    {
        var modal = WorldActionExecutor.ClassifyMapInventoryModal(script, scroll);
        bool windowReady = false;
        bool consumed = false;
        bool retained = true;
        using (var h = new WorldFrameHarness("use_inventory_item", before =>
        {
            var trigger = WorldActionExecutor.WorldTriggerResult.PendingEvaluation(before, "inventory chooser",
                (after, deadline) => WorldActionExecutor.EvaluateMapInventoryModal(modal, reward,
                    delayedConsumption, consumed, retained, windowReady && bound, deadline, "inventory chooser"));
            trigger.frameSignal = () => windowReady ? (object)Tuple.Create(consumed, retained) : null;
            return trigger;
        }))
        {
            h.Tick(1, 150);
            windowReady = true;
            h.Snapshot = FrameSnapshot(reward ? "reward" : modal == WorldActionExecutor.MapInventoryModal.Skill
                ? "select_skill" : "select_item");
            if (!delayedConsumption)
            {
                h.Tick(2, 200);
                Assert(h.Result == null, "opening a window without required consumption is still pending");
                consumed = true;
                retained = false;
            }
            h.Tick(3, 250);
            if (!bound)
            {
                Assert(h.Result == null, "an old, foreign or unreadable window is insufficient");
                h.Tick(4, 15000);
            }
            var receipt = h.Receipt();
            Assert(h.Triggers == 1, "the native inventory use is submitted once");
            Assert(bound ? receipt.ok && receipt.verification.evidenceType == expectedEvidence &&
                receipt.status == (reward ? CommandStatus.Succeeded : CommandStatus.SucceededAwaitingModalChoice)
                : receipt.status == CommandStatus.OutcomeUnknown &&
                    receipt.verification.lifecyclePhase == "INVENTORY_USE_UNVERIFIED" &&
                    !receipt.verification.effectObserved && !receipt.retryable,
                "frame settlement requires the expected window and source evidence");
        }
    }

    private static void TestInventoryModalClassifications()
    {
        var item = WorldActionExecutor.MapInventoryModal.Item;
        foreach (var script in new[] { "ArtifactPouch", "EquipPouch", "SmallChest" })
            Assert(WorldActionExecutor.ClassifyMapInventoryModal(script, null) == item, script);
        Assert(WorldActionExecutor.ClassifyMapInventoryModal("FriendShipPouch", null) ==
            WorldActionExecutor.MapInventoryModal.Gift, "gift window");
        Assert(WorldActionExecutor.ClassifyMapInventoryModal("RedHammer", null) ==
            WorldActionExecutor.MapInventoryModal.EquipmentTarget, "consume on target");
        Assert(WorldActionExecutor.ClassifyMapInventoryModal("Celestial", null) ==
            WorldActionExecutor.MapInventoryModal.Enforce, "enforcement window");
        var incomplete = WorldActionExecutor.EvaluateMapInventoryModal(item, false, true, false, false,
            true, true, null);
        Assert(incomplete.status == CommandStatus.OutcomeUnknown, "deferred selection must retain the exact source");
        var wrongWindow = WorldActionExecutor.EvaluateMapInventoryModal(item, true, false, true, false,
            true, true, null);
        Assert(wrongWindow.status == CommandStatus.OutcomeUnknown, "an item-only chooser cannot settle on a reward window");
    }

    private static void TestFrameControlGeneration()
    {
        using (var h = new WorldFrameHarness("overworld_interact_tile",
            before => WorldActionExecutor.WorldTriggerResult.Ok(before, "unreachable")))
        {
            h.Commands.InvalidateControl();
            h.Tick(1, 10);
            var result = h.Receipt();
            int status;
            var replay = h.Commands.Execute(h.Request, CancellationToken.None, out status);
            Assert(h.HttpStatus == 409 && result.errorCode == "HUMAN_CONTROL" && h.Triggers == 0 &&
                replay.duplicate && replay.errorCode == result.errorCode, "a short hold invalidates the queued frame");
            AssertControlRejection(result, h.Request);
            AssertControlRejection(replay, h.Request);
        }
    }

    private static void TestWalkingInputCleanup(bool moved)
    {
        var job = new WorldActionExecutor.LocomotionJob(1000);
        WorldActionExecutor.BindWalkStop(job, null, null);
        bool takeover = !moved;
        job.BindPermission(() => takeover ? "HUMAN_CONTROL" : null);
        int stops = 0;
        Action stopMotion = () => stops++;
        Assert(job.TryBeginWrite(stopMotion) == moved, "takeover gates the first movement");
        if (moved) Assert(job.TryBeginWrite(stopMotion), "a second movement still owns one input");
        takeover = true;
        job.StopIfDenied();  // StopCoroutine need not dispose the iterator.
        Assert(stops == (moved ? 1 : 0), "forced stop only releases acquired input");
        job.ReleaseMotion(); // A later iterator finally must not clear the player's selection.
        Assert(stops == (moved ? 1 : 0) && job.Completed && job.WriteStarted == moved &&
            job.Interruption == "HUMAN_CONTROL", "cleanup neither invents nor repeats a native write");
    }

    private static void TestHopeDoorFirstWrite(bool denyBefore)
    {
        int calls = 0;
        bool takeover = false, marked = false, triggered = false;
        var job = new WorldActionExecutor.LocomotionJob(1000);
        job.BindPermission(() => takeover ? "HUMAN_CONTROL" : null);
        using (var h = new WorldFrameHarness("overworld_move_direction", before =>
        {
            // StartCoroutine runs all of this before its first yield on initial contact.
            takeover = denyBefore;
            triggered = WorldActionExecutor.HopeDoorReached(true, true, true) &&
                WorldActionExecutor.InvokeHopeDoor(job, () =>
                {
                    marked = job.WriteStarted;
                    calls++;
                    takeover = true;
                });
            bool completedNormally = !job.CancelRequested;
            job.ReleaseMotion();
            job.Complete(completedNormally, false, null);
            return WorldActionExecutor.WorldTriggerResult.WithLocomotion(before, job);
        }, ArkPassageFrame(21, "ark")))
        {
            h.Tick(1, 0);
            h.Snapshot = ArkPassageFrame(22, "ark");
            h.Tick(2, 20);
            var receipt = h.Receipt();
            if (denyBefore)
            {
                Assert(!triggered && calls == 0 && !job.WriteStarted && h.HttpStatus == 409 && h.Captures == 1,
                    "no door callback or movement after takeover");
                AssertControlRejection(receipt, h.Request);
                return;
            }
            Assert(triggered && marked && calls == 1 && h.HttpStatus == 504 && !receipt.ok &&
                receipt.status == CommandStatus.OutcomeUnknown && receipt.executionStage == ExecutionStage.SideEffectPossible &&
                receipt.worldSnapshot.sequence == 22 && receipt.verification.executed && !receipt.retryable &&
                receipt.verification.lifecyclePhase == "HUMAN_CONTROL" &&
                receipt.verification.retryPolicy == "DO_NOT_RETRY_SAME_INTENT",
                "takeover after an immediate Hope door callback cannot prove non-execution");
        }
    }

    private static void TestWalkControl(bool moved, bool human, bool legacy)
    {
        var slot = new ActiveSaveSlotDto { slotName = "Save3", index = 2 };
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var grant = new PlayerGrant(dir, "walk");
        grant.Bind(28767);
        try
        {
            grant.Grant(slot);
            string file = System.IO.Path.Combine(dir, "control-28767.key");
            string key = (string)Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(file))["token"];
            int writes = 0, stops = 0;
            var job = new WorldActionExecutor.LocomotionJob(1000);
            job.StopFrameWalk = () =>
            {
                stops++;
                job.Complete(true, true, "iterator disposed during stop");
            };
            using (var h = new WorldFrameHarness(legacy ? "overworld_move_direction" : "overworld_interact_tile",
                before =>
                {
                    var trigger = WorldActionExecutor.WorldTriggerResult.WithLocomotion(before, job);
                    trigger.customSettleEvaluator = (after, deadline) => { writes++; return null; };
                    return legacy ? trigger.SettleOnLegacyPath() : trigger;
                }, grant: grant.BindCheck(key, () => slot)))
            {
                h.Tick(1, 0);
                if (moved && job.TryBeginWrite()) writes++;
                if (human)
                {
                    h.Commands.HumanControlRequested = () => true;
                    Assert(h.Commands.HumanControl, "takeover observed between physics steps");
                    h.Commands.HumanControlRequested = () => false;
                }
                else
                {
                    grant.Revoke();
                    grant.Grant(slot);
                    h.Request.CheckGrant = () => true;
                }
                if (legacy)
                {
                    h.World.CheckWalkPermission();
                    Assert(SpinWait.SpinUntil(() => h.Dispatcher.PendingCount == 1, 2000), "legacy read-only snapshot");
                    h.Dispatcher.Drain();
                }
                else
                {
                    if (job.TryBeginWrite()) writes++; // next step or arrival interaction
                    h.Tick(2, 20);
                }
                var receipt = h.Receipt();
                string denial = human ? "HUMAN_CONTROL" : "PLAYER_GRANT_REQUIRED";
                Assert(writes == (moved ? 1 : 0) && stops == 1 && job.Completed && !job.Succeeded &&
                    !job.ImmediateConfirm && job.Interruption == denial && !job.TryBeginWrite(),
                    "no further motion, interaction or success on iterator disposal");
                if (human && !moved)
                {
                    Assert(h.HttpStatus == 409 && (legacy || h.Captures == 1), "takeover before the first movement");
                    AssertControlRejection(receipt, h.Request);
                    return;
                }
                Assert(h.Captures == 2 && receipt.worldSnapshot != null && !receipt.retryable &&
                    receipt.verification.lifecyclePhase == denial && receipt.status ==
                        (moved ? CommandStatus.OutcomeUnknown : CommandStatus.Rejected) &&
                    receipt.errorCode == (moved ? "OUTCOME_UNKNOWN" : denial) &&
                    h.HttpStatus == (moved ? 504 : 403), "read-only receipt reflects possible movement");
            }
        }
        finally
        {
            grant.Revoke();
            if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir);
        }
    }

    private static void TestFrameStall(bool stop)
    {
        int cleanups = 0;
        using (var h = new WorldFrameHarness("dialogue_advance", before =>
        {
            var trigger = WorldActionExecutor.WorldTriggerResult.PendingEvaluation(before, "stalled",
                (after, deadline) => WorldActionExecutor.CustomSettleDecision.Continue());
            trigger.frameCleanup = () => cleanups++;
            return trigger;
        }, timeoutMs: 300, faultGraceMs: 100))
        {
            h.Tick(1, 0);
            var result = h.WaitForReceipt();
            int status;
            var contender = h.Commands.Execute(PlayReq("while-stalled", 2), CancellationToken.None, out status);
            Assert(h.HttpStatus == 504 && result.status == CommandStatus.OutcomeUnknown &&
                result.errorCode == "OUTCOME_UNKNOWN" && !result.retryable && cleanups == 0 && h.Triggers == 1 &&
                h.Commands.IsActionInFlight && status == 409 && contender.errorCode == "ACTION_IN_FLIGHT",
                "HTTP is bounded independently of a frozen frame clock and the lease stays isolated");
            if (stop) h.World.StopFrameSettlement();
            else h.Tick(2, 301);
            Assert(SpinWait.SpinUntil(() => !h.Commands.IsActionInFlight, 2000) && cleanups == 1, "real cleanup released");
            var replay = h.Commands.Execute(h.Request, CancellationToken.None, out status);
            Assert(replay.duplicate && replay.status == CommandStatus.OutcomeUnknown && h.TerminalWrites == 1,
                "late end cannot overwrite the original receipt");
        }
    }

    private static void TestStallDuringLegacyHandoff()
    {
        using (var entered = new ManualResetEventSlim())
        using (var resume = new ManualResetEventSlim())
        {
            var job = new WorldActionExecutor.LocomotionJob(1000);
            using (var h = new WorldFrameHarness("overworld_move_direction", before =>
            {
                entered.Set();
                resume.Wait(5000);
                return WorldActionExecutor.WorldTriggerResult.WithLocomotion(before, job).SettleOnLegacyPath();
            }, timeoutMs: 300, faultGraceMs: 100))
            {
                var native = System.Threading.Tasks.Task.Run(() => h.Tick(1, 0));
                try
                {
                    Assert(entered.Wait(2000) && h.WaitForReceipt().status == CommandStatus.OutcomeUnknown &&
                        h.Commands.IsActionInFlight, "caller released while native trigger is blocked");
                }
                finally { resume.Set(); }
                Assert(native.Wait(2000) && h.Commands.IsActionInFlight && !job.DoneEvent.WaitOne(0),
                    "legacy handoff is not the end of a walk");
                h.World.StopFrameSettlement();
                Assert(SpinWait.SpinUntil(() => !h.Commands.IsActionInFlight, 2000) &&
                    job.DoneEvent.WaitOne(0) && h.TerminalWrites == 1, "native stop ends retained ownership");
            }
        }
    }

    private static void TestFrameLeaseAndDisconnect()
    {
        bool proof = false;
        using (var h = new WorldFrameHarness("use_inventory_item", before =>
        {
            var trigger = WorldActionExecutor.WorldTriggerResult.PendingEvaluation(before, "disconnect",
                (after, deadline) => WorldActionExecutor.EvaluateGiftPouchOpen(proof, proof, deadline, "pouch"));
            trigger.frameSignal = () => proof ? (object)1 : null;
            return trigger;
        }))
        {
            h.Tick(1, 10);
            h.Client.Cancel();
            int status;
            var busy = h.Commands.Execute(new CommandRequest { protocolVersion = BridgeProtocol.ProtocolVersion,
                commandId = "second", commandType = "use_inventory_item" }, CancellationToken.None, out status);
            Assert(status == 409 && busy.errorCode == "ACTION_IN_FLIGHT" && h.TerminalWrites == 0,
                "disconnect leaves the original lease in flight");
            proof = true;
            h.Tick(2, 3700);
            Assert(h.Receipt().ok && h.TerminalWrites == 1, "settlement still registers the receipt");
            var replay = h.Commands.Execute(h.Request, CancellationToken.None, out status);
            Assert(replay.ok && h.Triggers == 1 && h.TerminalWrites == 1, "retry reads history without another trigger or registration");
        }
    }

    private static void TestFrameAdmission(bool cancel)
    {
        using (var h = new WorldFrameHarness("overworld_move_tile", _ => { throw new Exception("unexpected trigger"); }))
        {
            if (cancel) h.Client.Cancel();
            h.Tick(1, cancel ? 1 : 15000);
            var receipt = h.Receipt();
            Assert(h.Triggers == 0 && h.Captures == 0 && receipt.executionStage == ExecutionStage.NotStarted &&
                receipt.errorCode == (cancel ? "SHUTTING_DOWN" : "MAIN_THREAD_NOT_STARTED_TIMEOUT") &&
                receipt.retryable != cancel, "cancel or expire before invoking the engine");
        }
    }

    private static void TestFrameDeadlineStopsOutstandingWalk()
    {
        var job = new WorldActionExecutor.LocomotionJob(3000, true);
        int stops = 0;
        job.StopFrameWalk = () => stops++;
        using (var h = new WorldFrameHarness("overworld_move_tile",
            before => WorldActionExecutor.WorldTriggerResult.WithLocomotion(before, job)))
        {
            h.Tick(1, 50);
            h.Tick(2, 15000);
            Assert(job.CancelRequested && job.DeadlineReached && h.Commands.IsActionInFlight,
                "the native walk budget requests cancellation while the lease stays held");
            h.Tick(3, 16500);
            var receipt = h.Receipt();
            Assert(stops == 1 && h.Captures == 1 && receipt.errorCode == "OUTCOME_UNKNOWN" && !receipt.retryable,
                "the overall deadline stops the outstanding walk before releasing the lease");
        }
    }

    private static void TestFrameDisableStopsActiveWork()
    {
        int stops = 0;
        int cleanups = 0;
        var job = new WorldActionExecutor.LocomotionJob(3000, true);
        job.StopFrameWalk = () => stops++;
        using (var h = new WorldFrameHarness("overworld_move_tile", before =>
        {
            var result = WorldActionExecutor.WorldTriggerResult.WithLocomotion(before, job);
            result.frameCleanup = () => cleanups++;
            return result;
        }))
        {
            h.Tick(1, 10);
            Assert(h.Triggers == 1 && h.Commands.IsActionInFlight, "disable occurs after the trigger");
            h.World.StopFrameSettlement();
            h.World.StopFrameSettlement();
            var receipt = h.Receipt();
            CommandResultDto stored;
            Assert(stops == 1 && cleanups == 1 && receipt.status == CommandStatus.OutcomeUnknown &&
                h.History.TryGet(h.Request.commandId, out stored) && stored.status == receipt.status,
                "without any more ticks, disable stops motion, cleans up once and stores a terminal receipt");

            int status;
            var blocked = h.Commands.Execute(new CommandRequest { protocolVersion = BridgeProtocol.ProtocolVersion,
                commandId = "disabled", commandType = "overworld_move_tile" }, CancellationToken.None, out status);
            Assert(status == 503 && blocked.executionStage == ExecutionStage.NotStarted && h.Triggers == 1,
                "the old lease is released and disabled admission rejects the new request");

            h.World.ResumeFrameSettlement();
            var next = new CommandRequest { protocolVersion = BridgeProtocol.ProtocolVersion, commandId = "enabled",
                commandType = "overworld_move_tile" };
            var resumed = System.Threading.Tasks.Task.Run(() =>
            {
                int nextStatus;
                return h.Commands.Execute(next, CancellationToken.None, out nextStatus);
            });
            Assert(SpinWait.SpinUntil(() => h.World.HasQueuedFrameSettlement, 3000), "re-enable restores admission");
            h.Tick(2, 20);
            Assert(h.Triggers == 2 && h.Commands.IsActionInFlight, "re-enabled engine starts the next command");
            h.World.StopFrameSettlement();
            Assert(resumed.Wait(3000) && !h.Commands.IsActionInFlight, "re-enabled work retains normal stop semantics");
        }
    }

    private static void TestFrameSynchronousStop(bool stopInTrigger)
    {
        var engine = new WorldFrameSettlementEngine<string>(() => 0);
        int cleanup = 0, probes = 0, aborts = 0;
        var work = engine.Enqueue(100, current =>
        {
            if (stopInTrigger) engine.Stop();
            current.Cleanup = () => { cleanup++; engine.Stop(); };
            current.CompleteInTriggerFrame = true;
            return _ =>
            {
                probes++;
                engine.Stop();
                return "late success";
            };
        }, (exit, error) => { aborts++; return exit.ToString(); });
        engine.Step(1);
        engine.Stop();
        Assert(work.Completion.Task.Result == "Stopped" && cleanup == 1 && aborts == 1 &&
            probes == (stopInTrigger ? 0 : 1), "synchronous stop completes and cleans up exactly once");
    }

    private static void TestLegacyArkWalkReleaseAfterHistory()
    {
        var job = new WorldActionExecutor.LocomotionJob(3000);
        using (var h = new WorldFrameHarness("overworld_interact_nearby",
            before => WorldActionExecutor.WorldTriggerResult.WithLocomotion(before, job).SettleOnLegacyPath()))
        using (var writing = new ManualResetEventSlim(false))
        using (var finishWriting = new ManualResetEventSlim(false))
        {
            h.History.BeforeMemoryUpsertHook = (id, terminal) =>
            {
                if (!terminal) return;
                h.TerminalWrites++;
                writing.Set();
                finishWriting.Wait(5000);
            };
            h.Tick(1, 10);
            h.Client.Cancel();
            try
            {
                Assert(writing.Wait(3000) && job.CancelRequested && !job.DoneEvent.WaitOne(0),
                    "the legacy walk has transferred completion while terminal history is blocked");
                job.DoneEvent.Set();
                Assert(!SpinWait.SpinUntil(() => !h.Commands.IsActionInFlight, 300),
                    "the walk stopping early does not release the write lease");
                int status;
                var busy = h.Commands.Execute(new CommandRequest { protocolVersion = BridgeProtocol.ProtocolVersion,
                    commandId = "while-storing", commandType = "overworld_interact_nearby" }, CancellationToken.None, out status);
                Assert(status == 409 && busy.errorCode == "ACTION_IN_FLIGHT", "a second write cannot overtake terminal storage");
            }
            finally { finishWriting.Set(); }
            var receipt = h.Receipt();
            CommandResultDto stored;
            Assert(h.History.TryGet(h.Request.commandId, out stored) && receipt.status == CommandStatus.OutcomeUnknown &&
                stored.status == receipt.status, "terminal storage precedes the lease release");
        }
    }

    private static void TestLegacyArkWalkDisableWithoutMoreTicks()
    {
        var job = new WorldActionExecutor.LocomotionJob(3000);
        int stops = 0;
        job.StopFrameWalk = () =>
        {
            stops++;
            Assert(!job.DoneEvent.WaitOne(0), "the lease still waits while native stop is running");
        };
        using (var h = new WorldFrameHarness("overworld_interact_nearby",
            before => WorldActionExecutor.WorldTriggerResult.WithLocomotion(before, job).SettleOnLegacyPath()))
        {
            h.Tick(1, 10);
            h.Client.Cancel();
            var receipt = h.WaitForReceipt();
            CommandResultDto stored;
            Assert(receipt.errorCode == "OUTCOME_UNKNOWN" && h.History.TryGet(h.Request.commandId, out stored) &&
                stored.status == receipt.status && h.Commands.IsActionInFlight && !job.DoneEvent.WaitOne(0),
                "handoff stores the terminal receipt and holds the lease while physics is suspended");

            h.Dispatcher.StopAccepting();
            h.World.StopFrameSettlement();
            h.World.StopFrameSettlement();
            Assert(SpinWait.SpinUntil(() => !h.Commands.IsActionInFlight, 3000) &&
                job.DoneEvent.WaitOne(0) && job.CancelRequested && stops == 1 && h.TerminalWrites == 1,
                "disable stops the handed-off walk once, signals completion and releases the lease without another tick");

            h.Dispatcher.ResumeAccepting();
            h.World.ResumeFrameSettlement();
            var next = System.Threading.Tasks.Task.Run(() =>
            {
                int status;
                return h.Commands.Execute(new CommandRequest { protocolVersion = BridgeProtocol.ProtocolVersion,
                    commandId = "after-legacy-stop", commandType = "overworld_move_tile" }, CancellationToken.None, out status);
            });
            Assert(SpinWait.SpinUntil(() => h.World.HasQueuedFrameSettlement, 3000), "the next command acquires the lease");
            job.Complete(true, true, "late iterator completion");
            Assert(h.Commands.IsActionInFlight && h.Commands.ActiveCommandId == "after-legacy-stop" &&
                !job.Succeeded && stops == 1, "late completion cannot release the next owner's lease");
            h.World.StopFrameSettlement();
            Assert(next.Wait(3000) && !h.Commands.IsActionInFlight && h.Triggers == 1,
                "the next owner releases its own lease without triggering another walk");
        }
    }

    private static void TestFrameNearbyStore()
    {
        object expectedStore = new object(), windowStore = new object();
        object previousWindow = new object(), foregroundWindow = previousWindow, snapshotWindow = previousWindow;
        int activations = 0;
        var store = FrameSnapshot("store");
        store.storeDetail = new StoreStateDto { subMode = "buy" };
        using (var h = new WorldFrameHarness("overworld_interact_nearby", before =>
            WorldActionExecutor.RouteNearbyInteraction(before,
                WorldActionExecutor.ClassifyNearbyEvent(false, false, typeof(FieldStore), null), () =>
            {
                activations++;
                var result = WorldActionExecutor.WorldTriggerResult.PendingEvaluation(before, "nearby store", null);
                WorldActionExecutor.BindStoreOpening(result, () => WorldActionExecutor.IsBoundBuyWindow(
                    expectedStore, windowStore, previousWindow, foregroundWindow, snapshotWindow)
                    ? foregroundWindow : null, () => result.detail);
                return result;
            }, () => { throw new Exception("the generic probe must not handle FieldStore"); })))
        {
            h.Tick(1, 10);
            h.Snapshot = store;
            h.Tick(2, 20);
            Assert(h.Commands.IsActionInFlight && h.Captures == 1, "a pre-existing window cannot settle the command");
            foregroundWindow = snapshotWindow = new object();
            h.Tick(3, 30);
            Assert(h.Commands.IsActionInFlight && h.Captures == 1, "a new window owned by another store cannot settle");
            windowStore = expectedStore;
            snapshotWindow = new object();
            h.Tick(4, 40);
            Assert(h.Commands.IsActionInFlight && h.Captures == 1, "the snapshot must represent the foreground buy window");
            snapshotWindow = foregroundWindow;
            h.Tick(5, 50);
            var receipt = h.Receipt();
            Assert(activations == 1 && receipt.ok && receipt.verification.evidenceType == "STORE_BUY_OPENED" &&
                receipt.worldSnapshot.storeDetail.subMode == "buy", "the nearby route uses the bound buy-window settler");
        }
    }

    private static void TestFrameNearbyRejectsUnsupportedTargets()
    {
        Func<WorldActionExecutor.WorldTriggerResult> activate = () => { throw new Exception("unexpected native activation"); };
        var before = FrameSnapshot("overworld");
        foreach (var target in new[] {
            Tuple.Create(true, false, typeof(RandomEventObject)),
            Tuple.Create(false, true, typeof(FieldStore)),
            Tuple.Create(false, false, typeof(Event_Book)),
            Tuple.Create(false, false, (Type)null) })
        {
            using (var h = new WorldFrameHarness("overworld_interact_nearby", snapshot =>
                WorldActionExecutor.RouteNearbyInteraction(snapshot,
                    WorldActionExecutor.ClassifyNearbyEvent(target.Item1, target.Item2, target.Item3, null), activate, activate)))
            {
                h.Tick(1, 10);
                var receipt = h.Receipt();
                Assert(h.HttpStatus == 409 && receipt.errorCode == "UNSUPPORTED_NEARBY_INTERACTION" &&
                    receipt.executionStage == ExecutionStage.Validating, "unsupported targets are rejected before activation");
            }
        }
        var result = WorldActionExecutor.RouteNearbyInteraction(before,
            WorldActionExecutor.ClassifyNearbyEvent(false, false, typeof(RandomEventObject), null),
            activate, () => WorldActionExecutor.WorldTriggerResult.Ok(before, "generic event"));
        Assert(result.triggered && result.detail == "generic event", "supported events retain the generic route");
    }

    private static void TestNearbyInteractionReaderExecutorParity()
    {
        var before = FrameSnapshot("overworld");
        foreach (var target in new[] {
            Tuple.Create(false, false, typeof(FieldStore), (string)null, "store"),
            Tuple.Create(false, false, typeof(RandomEventObject), (string)null, "event"),
            Tuple.Create(false, false, typeof(RandomEvent_Changed), (string)null, "event"),
            Tuple.Create(false, false, typeof(Stage6Chest), (string)null, "event"),
            Tuple.Create(false, false, typeof(StageCrimsonChest), (string)null, "event"),
            Tuple.Create(false, false, (Type)null, GameDataEditor.GDEItemKeys.FieldObject_AncientChest, "event"),
            Tuple.Create(true, false, typeof(RandomEventObject), (string)null, (string)null),
            Tuple.Create(false, true, typeof(FieldStore), (string)null, (string)null),
            Tuple.Create(false, false, typeof(Event_Book), (string)null, (string)null),
            Tuple.Create(false, false, (Type)null, (string)null, (string)null) })
        {
            var route = WorldActionExecutor.ClassifyNearbyEvent(target.Item1, target.Item2, target.Item3, target.Item4);
            var advertised = WorldStateReader.MakeNearbyInteractionAction("nearby", route);
            int activations = 0;
            var result = WorldActionExecutor.RouteNearbyInteraction(before, route,
                () => { activations++; return WorldActionExecutor.WorldTriggerResult.Ok(before, "store"); },
                () => { activations++; return WorldActionExecutor.WorldTriggerResult.Ok(before, "event"); });
            bool supported = target.Item5 != null;
            Assert(advertised.commandType == "overworld_interact_nearby" && advertised.enabled == supported &&
                result.triggered == supported && activations == (supported ? 1 : 0),
                "advertised eligibility matches execution for " + target);
            Assert(supported ? result.detail == target.Item5 && advertised.blockedReason == null :
                result.errorCode == "UNSUPPORTED_NEARBY_INTERACTION" && advertised.blockedReason == result.errorCode,
                "supported routes keep their delegate and unsupported routes share the rejection code");
        }
    }

    private static void TestFrameCompletionContinuation()
    {
        var engine = new WorldFrameSettlementEngine<string>(() => 0);
        var work = engine.Enqueue(100, _ => deadline => "settled", (exit, error) => "aborted");
        int owner = Thread.CurrentThread.ManagedThreadId;
        var continuation = work.Completion.Task.ContinueWith(_ => Thread.CurrentThread.ManagedThreadId,
            CancellationToken.None, System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously,
            System.Threading.Tasks.TaskScheduler.Default);
        engine.Step(1);
        Assert(!work.Completion.Task.IsCompleted, "trigger frame leaves settlement pending");
        engine.Step(2);
        Assert(continuation.Wait(3000) && continuation.Result != owner && work.Completion.Task.Result == "settled",
            "synchronous continuations cannot execute on the frame owner");
    }

    private static void TestFrameBloodyMistApply(bool bindOwner)
    {
        var offer = FrameSnapshot("bloody_mist");
        offer.bloodyMist = new BloodyMistDto { phase = "offer", targetLevel = 4, canApply = true };
        bool closed = false;
        bool appliedToCamp = false;
        int? actual = 3;
        int? complete = null;
        using (var h = new WorldFrameHarness("bloody_mist_apply", before =>
        {
            var trigger = WorldActionExecutor.VerifyTransition(before, "UI_BloodyMistUp.Apply",
                "BLOODY_MIST_LEVEL_APPLIED", "BLOODY_MIST_APPLY_UNVERIFIED", "IRREVERSIBLE",
                "DO_NOT_RETRY_SAME_INTENT", latest => latest.sceneMode == "bloody_mist" &&
                    CampActions.BloodyMistApplied(4, actual, complete, bindOwner, closed, appliedToCamp));
            trigger.frameSignal = () => Tuple.Create(actual, complete, closed, appliedToCamp);
            return trigger;
        }))
        {
            h.Snapshot = offer;
            h.Tick(1, 0);
            h.Tick(2, 100);
            actual = 4;
            complete = 4;
            h.Tick(3, 850);
            Assert(h.Result == null && h.TerminalWrites == 0, "a changed level alone cannot settle");
            closed = true;
            h.Tick(4, 900);
            Assert(h.Result == null && h.TerminalWrites == 0, "wait for the native camp-applied bit");
            appliedToCamp = true;
            h.Snapshot = FrameSnapshot("bloody_mist");
            h.Snapshot.bloodyMist = new BloodyMistDto { phase = "complete", targetLevel = 4 };
            h.Tick(5, bindOwner ? 1000 : 16000);
            var result = h.Receipt();
            Assert(h.Triggers == 1 && result.ok == bindOwner &&
                (bindOwner ? result.verification.evidenceType == "BLOODY_MIST_LEVEL_APPLIED"
                           : result.status == CommandStatus.OutcomeUnknown),
                "frame settlement needs the exact owner and executes Apply once");
        }
    }

    private static void TestBloodyMistClonedOptions()
    {
        var method = typeof(UI_BloodyMistUp).GetMethod("BloodyMist3Option", BindingFlags.Instance | BindingFlags.NonPublic);
        var callback = Delegate.CreateDelegate(typeof(Action<SkillButton>), Blank<UI_BloodyMistUp>(), method);
        var definitions = new[] { GameDataEditor.GDEItemKeys.Skill_S_BloodyMist3_0,
            GameDataEditor.GDEItemKeys.Skill_S_BloodyMist3_1 };
        for (int i = 0; i < definitions.Length; i++)
        {
            var option = new ModalOptionDto { key = Guid.NewGuid().ToString(), worldSkillDefinitionKey = definitions[i] };
            var index = WorldActionExecutor.BloodyMistChoiceIndex(option.WorldSkillDefinitionKey);
            Assert(index == i && WorldActionExecutor.IsBloodyMistChoiceCallback(callback, index),
                "native choice binds the cloned GUID to its definition index");
            Assert(WorldActionExecutor.BloodyMistChoiceApplied(index, "camp", () => true, 3, i) &&
                !WorldActionExecutor.BloodyMistChoiceApplied(index, "camp", () => true, 3, 1 - i),
                "only the chosen Blood Mist option settles");
            var wireOption = Newtonsoft.Json.Linq.JObject.Parse(StateSerializer.SerializeObject(option.Clone()));
            Assert((string)wireOption["key"] == option.key && wireOption["worldSkillDefinitionKey"] == null &&
                wireOption["WorldSkillDefinitionKey"] == null, "the published key stays the runtime GUID");
        }
        var unrelated = new ModalOptionDto { key = definitions[0], worldSkillDefinitionKey = "S_Unrelated" };
        Assert(!WorldActionExecutor.IsBloodyMistChoiceCallback(callback,
            WorldActionExecutor.BloodyMistChoiceIndex(unrelated.WorldSkillDefinitionKey)),
            "the native callback cannot certify an unrelated definition");
        unrelated.worldSkillDefinitionKey = null;
        Assert(WorldActionExecutor.BloodyMistChoiceIndex(unrelated.WorldSkillDefinitionKey) == 0,
            "missing KeyID can fall back to the instance key");
    }

    private static void TestBookChoiceUsesDefinitionKey(string owner)
    {
        var before = FrameSnapshot("select_skill");
        before.selectSkill = new ModalSelectionDto { modalSessionId = "book" };
        var after = FrameSnapshot("overworld");
        var option = new ModalOptionDto { key = Guid.NewGuid().ToString(),
            worldSkillDefinitionKey = "S_Selected", bookLearnerKey = owner };
        if (owner != "Lucy")
        {
            before.party.Add(new PartyMemberDto { key = owner });
            after.party.Add(new PartyMemberDto { key = owner, skillKeys = new List<string> { option.key } });
        }
        var baseline = WorldBookLearning.Skills(before, owner, definitionKeys: true);
        var learned = WorldBookLearning.Skills(after, owner, definitionKeys: true);
        var verify = WorldActionExecutor.VerifyBookChoice(before, option, baseline, () => true).customSettleEvaluator;
        learned.Add("S_Other");
        var unknown = verify(after, true);
        Assert(unknown.status == CommandStatus.OutcomeUnknown && unknown.errorCode == "BOOK_LEARNING_UNVERIFIED",
            "learning a different definition cannot certify the chosen option");
        learned[0] = option.WorldSkillDefinitionKey;
        var settled = verify(after, false);
        Assert(settled.ok && settled.evidenceType == "BOOK_SKILL_LEARNED",
            "the chosen definition settles despite the clone's runtime GUID");
    }

    private static void TestBloodyMistContinueDestinations()
    {
        var prior = new HashSet<int> { 11 };
        const string expected = "mist_unlock_reward";
        var camp = FrameSnapshot("camp");
        Assert(CampActions.BloodyMistContinueDestination(camp, () => true, prior, expected, () => null),
            "already unlocked: camp is restored");
        var popup = FrameSnapshot("bloody_mist");
        WorldStateReader.PublishEventOutcomeWindow(popup, typeof(UnlockWindow), 12, false);
        Assert(!CampActions.BloodyMistContinueDestination(popup, () => false, prior, expected, () => expected),
            "an invisible window is not a handoff");
        WorldStateReader.PublishEventOutcomeWindow(popup, typeof(UnlockWindow), 12, true);
        Assert(CampActions.BloodyMistContinueDestination(popup, () => false, prior, expected, () => expected),
            "first unlock: the new visible reward is a handoff");
        Assert(!CampActions.BloodyMistContinueDestination(popup, () => false, prior, expected, () => "other_item"),
            "an unrelated unlock cannot certify the handoff");
        WorldStateReader.PublishEventOutcomeWindow(popup, typeof(UnlockWindow), 11, true);
        Assert(!CampActions.BloodyMistContinueDestination(popup, () => false, prior, expected, () => expected),
            "a pre-existing window cannot certify the handoff");
        popup.activeUiType = "PassiveUnlock";
        popup.eventOutcomeWindowInstanceId = 12;
        Assert(!CampActions.BloodyMistContinueDestination(popup, () => false, prior, expected, () => expected),
            "an unrelated popup cannot certify the handoff");
    }

    private static void TestDoubleBattleWaveHandoff()
    {
        var before = new GameStateSnapshot { battleId = "encounter", sessionId = "session", sequence = 1,
            inBattle = true, turn = 4 };
        var reward = new GameStateSnapshot { battleId = before.battleId, sessionId = before.sessionId, sequence = 2,
            battleEnded = true, battleWave = 1 };
        GameStateReader.MarkBoundReward(reward, true);
        Assert(reward.waveRewardReady == true && reward.victoryRewardReady != true &&
            BattleTerminalSettlement.IsFirstWaveProgress(before, reward), "first-wave reward is intermediate");
        var gap = reward.Clone();
        gap.sequence++;
        gap.status = "between_waves";
        gap.waveRewardReady = null;
        Assert(BattleTerminalSettlement.IsFirstWaveProgress(before, gap), "native teardown gap is still the encounter");
        var second = gap.Clone();
        second.sequence++;
        second.battleWave = 2;
        second.battleEnded = false;
        second.inBattle = true;
        Assert(BattleTerminalSettlement.IsFirstWaveProgress(before, second) && second.battleId == before.battleId,
            "native second battle keeps the encounter identity");
        var final = second.Clone();
        final.sequence++;
        final.battleEnded = true;
        GameStateReader.MarkBoundReward(final, false);
        Assert(final.victoryRewardReady == true && final.waveRewardReady != true &&
            !BattleTerminalSettlement.IsFirstWaveProgress(second, final), "second wave alone can publish final victory");
        second.battleId = "other";
        Assert(!BattleTerminalSettlement.IsFirstWaveProgress(before, second), "unrelated battle cannot settle wave one");
        gap.sessionId = "other";
        Assert(!BattleTerminalSettlement.IsFirstWaveProgress(before, gap), "unrelated session cannot continue the encounter");

        var mist = Blank<BloodyMist>();
        var native = typeof(BloodyMist).GetMethod("DoubleBattle",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        var callback = Delegate.CreateDelegate(typeof(FieldSystem.BattleAfterDel), mist, native);
        Assert(BattleTerminalSettlement.HasDoubleBattleCallback(callback, mist) &&
            !BattleTerminalSettlement.HasDoubleBattleCallback(callback, Blank<BloodyMist>()),
            "handoff requires the native callback bound to this run's Blood Mist");
    }

    private static void TestDirectionalCampWallWithOpenRedWilderness()
    {
        var camp = FrameSnapshot("overworld");
        camp.overworld.isCamp = true;
        camp.overworld.stageKey = "Stage2_Camp";
        camp.overworld.worldX = 10f;
        camp.overworld.worldY = 20f;
        var job = new WorldActionExecutor.LocomotionJob(1000)
        {
            ReadRedWildernessTouched = () => false
        };
        using (var h = new WorldFrameHarness("overworld_move_direction", before =>
        {
            var trigger = WorldActionExecutor.WorldTriggerResult.WithLocomotion(before, job);
            trigger.settleThroughRequestTimeout = true;
            trigger.frameSignal = () => job.Completed;
            trigger.customSettleEvaluator = (_, timedOut) =>
                WorldActionExecutor.EvaluateRedWildernessWalk(before, camp, true, false, timedOut, job.Detail);
            return trigger;
        }))
        {
            h.Snapshot = camp;
            h.Tick(1, 0);
            string reason = WorldActionExecutor.DirectionalWalkNoMovementReason("BLOCKED_BY_WALL", true, true, 0f);
            Assert(reason == "BLOCKED_BY_WALL", "a stationary, uninterrupted walk hit an ordinary wall");
            job.Complete(false, false, "stopReason=BLOCKED_BY_WALL", reason, 409);
            h.Tick(2, 250);
            // Let old settlement reach its deadline so this test can assert on its terminal receipt.
            h.Tick(3, 31000);
            var receipt = h.Receipt();
            Assert(h.HttpStatus == 409 && receipt.status == CommandStatus.Rejected &&
                receipt.errorCode == "BLOCKED_BY_WALL", "an untouched RedWall must preserve the ordinary wall rejection");
        }
    }

    private static void TestRedWildernessArrivalAndKeyVending()
    {
        var before = FrameSnapshot("overworld");
        before.sequence = 1;
        before.overworld.isCamp = true;
        before.overworld.stageKey = "Stage2_Camp";
        var after = FrameSnapshot("overworld", 0, 3);
        after.sequence = 2;
        after.unitySceneName = "Field";
        before.party.Add(new PartyMemberDto { key = "Hein" });
        after.overworld.mapReady = true;
        before.runMeta = new RunMetaDto { stageNum = 3 };
        after.party.Add(new PartyMemberDto { key = "Hein" });
        after.runMeta = new RunMetaDto { stageNum = 3, gameStarted = true, stageKey = GameDataEditor.GDEItemKeys.Stage_Stage_Crimson };
        after.overworld.stageKey = GameDataEditor.GDEItemKeys.Stage_Stage2_2;
        Assert(!CampActions.RedWildernessReady(before, after, true), "Stage2_2 is the normal route");
        after.overworld.stageKey = GameDataEditor.GDEItemKeys.Stage_Stage_Crimson;
        Assert(WorldActionExecutor.FieldAdvanceDestination(after.overworld.stageKey, 3) ==
            GameDataEditor.GDEItemKeys.Stage_Stage_Crimson_2, "Crimson's native exit leads to Crimson 2");
        after.overworld.movementLocked = true;
        Assert(!CampActions.RedWildernessReady(before, after, true), "wait for the ready native player");
        after.overworld.movementLocked = false;
        Assert(CampActions.RedWildernessReady(before, after, true) &&
            !CampActions.RedWildernessReady(before, after, false), "only the bound run can arrive");
        var settlement = WorldActionExecutor.EvaluateRedWildernessWalk(before, after, true, false, false, "walk");
        Assert(settlement.ok && settlement.evidenceType == "RED_WILDERNESS_ENTERED", "native Crimson arrival settles movement");
        after.sceneMode = "dialogue";
        after.dialogue = new DialogueStateDto();
        Assert(WorldActionExecutor.EvaluateRedWildernessWalk(before, after, true, true, false, "walk").ok &&
            !WorldActionExecutor.EvaluateRedWildernessWalk(before, after, true, false, true, "walk").ok,
            "only the bound memory dialogue can hand off before arrival");
        string key = GameDataEditor.GDEItemKeys.Item_Misc_Item_Key;
        Assert(CampActions.KeyVendingPurchaseObserved(500, 100, true, key, 1) &&
            !CampActions.KeyVendingPurchaseObserved(500, 100, false, key, 1) &&
            !CampActions.KeyVendingPurchaseObserved(500, 101, true, key, 1) &&
            !CampActions.KeyVendingPurchaseObserved(500, 100, true, "different", 1),
            "vending requires the exact cost and one key in its own reward");
    }

    private static void TestVisibleDebuffCategories()
    {
        var keys = new[] { GameDataEditor.GDEItemKeys.BuffTag_DOT,
            GameDataEditor.GDEItemKeys.BuffTag_CrowdControl, GameDataEditor.GDEItemKeys.BuffTag_Debuff };
        var categories = new[] { "pain", "interference", "weakening" };
        for (int i = 0; i < keys.Length; i++)
        {
            Assert(GameStateReader.VisibleDebuffCategory(true, keys[i]) == categories[i] &&
                GameStateReader.VisibleDebuffCategory(false, keys[i]) == null, "native border category");
            var status = new StatusEffectDto { name = "Visible", debuff = true, category = categories[i] };
            string json = StateSerializer.SerializeObject(status.Clone());
            Assert(json.Contains(categories[i]) && !json.Contains(keys[i]), "serialize the visible label without native tags");
        }
        var hidden = Blank<Buff>();
        Assert(GameStateReader.ReadVisibleStatus(hidden) == null &&
            GameStateReader.VisibleDebuffCategory(true, "private tag") == null, "missing and unknown data stay private");
    }

    // Avoid the native CharInfoSkillData constructor, which calls UnityEngine.Random.
    private static CharInfoSkillData NewSacrificeTestSkill(string key, int seed)
    {
        var skill = Blank<CharInfoSkillData>();
        typeof(CharInfoSkillData).GetField("_Seed", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(skill, seed);
        skill.SkillInfo = Blank<GameDataEditor.GDESkillData>();
        typeof(GameDataEditor.GDESkillData).GetField("_KeyID", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(skill.SkillInfo, key);
        return skill;
    }

    private static void TestKnowledgeSacrifice()
    {
        var selected = NewSacrificeTestSkill("S_Mement_0", 10);
        var duplicate = NewSacrificeTestSkill("S_Mement_0", 11);
        var displayed = NewSacrificeTestSkill("S_Mement_0", 10);
        var replacement = NewSacrificeTestSkill(GameDataEditor.GDEItemKeys.Skill_S_SacrificeSkill, 12);
        var owner = Blank<Character>();
        var foreign = Blank<Character>();
        var master = Blank<BattleAlly>();
        master.Info = owner;
        var button = Blank<SkillButton>();
        var cachedPointer = typeof(UnityEngine.Object).GetField("m_CachedPtr", BindingFlags.Instance | BindingFlags.NonPublic);
        cachedPointer.SetValue(button, new IntPtr(1));
        cachedPointer.SetValue(master, new IntPtr(2));
        button.ClickDelegate = Blank<RE_SacrificeSkill>().ButtonDel;

        var skill = new Skill { Master = master, MyButton = button, CharinfoSkilldata = displayed };
        var option = new ModalOptionDto { worldSkill = skill, worldLearner = owner, optionIndex = 0, key = "runtime-row-key", interactable = true };
        var before = new WorldSnapshotDto { sceneMode = "select_skill", sessionId = "s", stateHash = "before",
            selectSkill = new ModalSelectionDto { modalSessionId = "sacrifice" } };
        before.selectSkill.options.Add(option);
        var latest = new WorldSnapshotDto { sceneMode = "event", sessionId = "s", stateHash = "after" };
        var run = Blank<TempSaveData>();
        run.Party = new List<Character> { owner, foreign };
        var prior = PlayData.TSavedata;
        try
        {
            PlayData.TSavedata = run;
            var native = new FakeLevelUpPrimitives { OnWorldSkillSelect = () => true };
            var exec = new WorldActionExecutor(new MainThreadDispatcher(), () => latest, null, levelUpPrimitives: native);
            var payload = new CommandPayload { optionIndex = 0 };
            foreign.SkillDatas = new List<CharInfoSkillData> { selected };
            owner.SkillDatas = new List<CharInfoSkillData> { selected, duplicate };
            option.worldLearner = foreign;
            var rejected = exec.ExecWorldSelectSkill(before, payload);
            Assert(!rejected.triggered && rejected.httpStatusCode == 409 &&
                rejected.errorCode == "MIDGAME_SKILL_CHOICE_UNAVAILABLE", "Reject a different party owner with the same skill reference.");

            option.worldLearner = owner;
            owner.SkillDatas = new List<CharInfoSkillData> { duplicate };
            rejected = exec.ExecWorldSelectSkill(before, payload);
            Assert(!rejected.triggered && rejected.httpStatusCode == 409 &&
                rejected.errorCode == "MIDGAME_SKILL_CHOICE_UNAVAILABLE" && native.WorldSkillSelectCalls == 0,
                "A duplicate definition does not substitute for the missing instance.");

            owner.SkillDatas = new List<CharInfoSkillData> { selected, duplicate };
            var trigger = exec.ExecWorldSelectSkill(before, payload);
            Assert(trigger.triggered && native.WorldSkillSelectCalls == 1, "The runtime row and exact owner instance pass.");
            owner.SkillDatas = new List<CharInfoSkillData> { selected, replacement };
            Assert(!trigger.customSettleEvaluator(latest, true).ok, "Removing the wrong duplicate remains unknown.");
            owner.SkillDatas = new List<CharInfoSkillData> { duplicate, replacement };
            Assert(!trigger.customSettleEvaluator(before, false).done, "The source selector still owns input.");
            var success = trigger.customSettleEvaluator(latest, false);
            Assert(success.ok && success.evidenceType == "KNOWLEDGE_SACRIFICED", "The exact selected instance was replaced.");
            Assert(WorldActionExecutor.KnowledgeSacrificeObserved(new List<CharInfoSkillData> { selected, duplicate },
                new List<CharInfoSkillData> { duplicate }, selected, 1), "Native optional pruning can remove the newly added placeholder.");
        }
        finally { PlayData.TSavedata = prior; }
    }

    private static void TestItemHubAndTeleportSettlement()
    {
        var before = new WorldSnapshotDto { sessionId = "s", stateHash = "before", sceneMode = "ark",
            ark = new ArkStateDto { area = "exterior" } };
        var latest = new WorldSnapshotDto { sessionId = "s", stateHash = "after", sceneMode = "ark",
            ark = new ArkStateDto { area = "bedroom" } };
        var arrival = new WorldSnapshotDto { sessionId = "s", stateHash = "after", sceneMode = "overworld",
            overworld = new OverworldMapDto { mapReady = true, playerX = 12, playerY = 7 } };
        var checks = new[] {
            Tuple.Create("discard_inventory_item", "INVENTORY_ITEM_DISCARDED",
                (Func<bool>)(() => WorldActionExecutor.DiscardObserved(true, false, 4, 2, 2)),
                (Func<bool>)(() => WorldActionExecutor.DiscardObserved(false, true, 4, 2, 2))),
            Tuple.Create("reward_claim_item", "REWARD_ITEM_CLAIMED",
                (Func<bool>)(() => WorldActionExecutor.ItemTransferObserved(true, 100, 126, 26)),
                (Func<bool>)(() => WorldActionExecutor.ItemTransferObserved(true, 100, 100, 26))),
            Tuple.Create("event_take_item", "EVENT_ITEM_TAKEN",
                (Func<bool>)(() => WorldActionExecutor.ItemTransferObserved(true, 2, 3, 1)),
                (Func<bool>)(() => WorldActionExecutor.ItemTransferObserved(false, 2, 3, 1))),
            Tuple.Create("field_interact_object", "HUB_OBJECT_INTERACTED",
                (Func<bool>)(() => WorldActionExecutor.HubInteractionObserved(before, latest, null)),
                (Func<bool>)(() => WorldActionExecutor.HubInteractionObserved(before,
                    new WorldSnapshotDto { sessionId = "s", stateHash = "different", sceneMode = "ark",
                        ark = before.ark, fieldPosition = new Vector2(2, 0) }, new Vector2(2, 0)))),
            Tuple.Create("overworld_teleport_tile", "TELEPORT_TILE_ARRIVED",
                (Func<bool>)(() => WorldActionExecutor.TravelArrivalObserved(before, arrival, 12, 7, true, true, true)),
                (Func<bool>)(() => WorldActionExecutor.TravelArrivalObserved(before, arrival, 12, 6, true, true, false))),
        };
        foreach (var check in checks)
        {
            Assert(WorldActionExecutor.UsesFrameSettlement(check.Item1), check.Item1);
            var success = WorldActionExecutor.VerifyTransition(before, check.Item1, check.Item2, "UNVERIFIED",
                "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", _ => check.Item3());
            Assert(success.customSettleEvaluator(latest, false).evidenceType == check.Item2, check.Item1 + " observed effect");
            var failure = WorldActionExecutor.VerifyTransition(before, check.Item1, check.Item2, "UNVERIFIED",
                "IRREVERSIBLE", "DO_NOT_RETRY_SAME_INTENT", _ => check.Item4());
            Assert(!failure.customSettleEvaluator(latest, false).done &&
                failure.customSettleEvaluator(latest, true).status == CommandStatus.OutcomeUnknown, check.Item1 + " unknown effect");
        }
        latest.sceneMode = "dialogue";
        latest.dialogue = new DialogueStateDto();
        Assert(WorldActionExecutor.HubInteractionObserved(before, latest, null), "A published dialogue confirms the hub action.");
        Assert(!WorldActionExecutor.DiscardObserved(true, false, 4, 3, 2), "The discarded stack delta must match.");
    }

    private static void TestTravelFieldReadiness()
    {
        foreach (string command in new[] { "overworld_map_fast_travel", "overworld_open_map", "overworld_close_map" })
            Assert(WorldActionExecutor.UsesFrameSettlement(command), command);
        Assert(TestOverworldReadiness(OverworldInputMode.Field).Ready, "Field inputs ready.");
        foreach (string gate in new[] { "field_active", "map_matches", "camera_ready", "loop_inactive",
            "fade_invisible", "no_travel_pending", "no_don_update", "no_delay_wait", "no_cam_stop",
            "no_interruption" })
        {
            foreach (OverworldInputMode mode in Enum.GetValues(typeof(OverworldInputMode)))
                Assert(TestOverworldReadiness(mode, gate).FailedGates.SequenceEqual(new[] { gate }), mode + " requires " + gate);
        }
        var before = new WorldSnapshotDto { sessionId = "s" };
        var arrival = new WorldSnapshotDto { sessionId = "s", sceneMode = "overworld",
            overworld = new OverworldMapDto { playerX = 12, playerY = 7, mapReady = true } };
        Assert(!WorldActionExecutor.TravelArrivalObserved(before, arrival, 12, 7, false, true, true), "Reject a different map with the same coordinates.");
        Assert(!WorldActionExecutor.TravelArrivalObserved(before, arrival, 12, 7, true, true, false), "Grid and physical landing must agree.");
        Assert(WorldActionExecutor.TravelArrivalObserved(before, arrival, 12, 7, true, true, true), "Native field and camera have settled.");
    }

    private static WorldActionExecutor.OverworldReadiness TestOverworldReadiness(OverworldInputMode mode, params string[] blocked)
    {
        var gates = new[] { "field_active", "player_visible", "player_rigidbody", "no_don_update", "no_delay_wait",
            "no_cam_stop", "no_interruption", "no_movement_lock", "map_matches", "camera_ready", "camera_settled",
            "loop_inactive", "fade_invisible", "no_travel_pending" };
        return new WorldActionExecutor.OverworldReadiness(mode, gates.ToDictionary(gate => gate, gate => !blocked.Contains(gate)));
    }

    private static void TestInterruptedHexLoad()
    {
        var map = new object();
        var tile = new object();
        var cells = new object[1, 2] { { tile, null } };
        Assert(WorldActionExecutor.GridCell(cells, 0, 0) == tile &&
            WorldActionExecutor.GridCell(cells, 0, 1) == null &&
            WorldActionExecutor.GridCell(cells, -1, 0) == null &&
            WorldActionExecutor.GridCell(cells, 1, 0) == null &&
            WorldActionExecutor.GridCell<object>(null, 0, 0) == null, "bounds include a real origin");
        Assert(WorldActionExecutor.HexPositionBound(map, map, tile, tile) &&
            !WorldActionExecutor.HexPositionBound(map, null, tile, tile) &&
            !WorldActionExecutor.HexPositionBound(map, new object(), tile, tile) &&
            !WorldActionExecutor.HexPositionBound(map, map, null, null) &&
            !WorldActionExecutor.HexPositionBound(map, map, tile, new object()), "map and tile must both match");
        var gates = TestOverworldReadiness(OverworldInputMode.Field).Gates;
        gates["hex_position_bound"] = false;
        var guard = new WorldActionExecutor.OverworldReadiness(OverworldInputMode.Field, gates);
        var snap = FrameSnapshot("overworld", 0, 0);
        snap.overworld.visibleTiles.Add(new VisibleTileDto { x = 14, y = 9 });
        WorldStateReader.PopulateOverworldActions(snap, guard);
        Assert(!guard.Ready && snap.decisionReadiness == "TRANSITIONING" && snap.availableWorldActions.Count == 0,
            "a partly built stage must not offer movement even with visible tiles");
    }

    private static void TestOverworldGateDiagnostics()
    {
        var field = TestOverworldReadiness(OverworldInputMode.Field, "player_visible", "camera_settled");
        Assert(!field.Ready && field.FailedGates.SequenceEqual(new[] { "player_visible" }), "Field input requires its player to be visible.");
        var fullMap = TestOverworldReadiness(OverworldInputMode.FullMap, "player_visible", "player_rigidbody", "camera_settled");
        Assert(fullMap.Ready && fullMap.FailedGates.Count == 0 && !fullMap.Gates["player_visible"] &&
            !fullMap.Gates["player_rigidbody"], "The full map reports the hidden player and missing body without blocking input.");
        Assert(TestOverworldReadiness(OverworldInputMode.FieldArrival, "camera_settled").FailedGates.SequenceEqual(
            new[] { "camera_settled" }), "Field arrival requires settled camera motion.");
        var gates = TestOverworldReadiness(OverworldInputMode.Field, "player_visible").Gates;
        gates["map_matches"] = WorldActionExecutor.OverworldMapMatches(false, false, true, true);
        var mismatch = new WorldActionExecutor.OverworldReadiness(OverworldInputMode.Field, gates);
        Assert(mismatch.FailedGates.SequenceEqual(new[] { "map_matches", "player_visible" }),
            "Late-frame MapMode disagreement and hidden player name their exact failures.");
        gates = TestOverworldReadiness(OverworldInputMode.FullMap, "player_visible").Gates;
        gates["map_matches"] = WorldActionExecutor.OverworldMapMatches(true, true, false, true);
        Assert(new WorldActionExecutor.OverworldReadiness(OverworldInputMode.FullMap, gates)
            .FailedGates.SequenceEqual(new[] { "map_matches" }), "The open map waits for LateUpdate to publish MapMode.");
        var snapshot = new WorldSnapshotDto { sceneMode = "overworld", overworld = new OverworldMapDto() };
        var rejection = WorldActionExecutor.RejectFieldTransition(snapshot, mismatch);
        Assert(rejection.httpStatusCode == 409 && rejection.errorCode == "FIELD_TRANSITION_PENDING" &&
            rejection.message.EndsWith("failedGates=[map_matches,player_visible]", StringComparison.Ordinal),
            "Transition rejection includes the exact required failing gate names.");

        string hash = WorldStateReader.ComputeWorldStateHash(snapshot);
        snapshot.overworld.gates = mismatch.Gates;
        snapshot.overworld.failedGates = mismatch.FailedGates;
        Assert(WorldStateReader.ComputeWorldStateHash(snapshot) == hash, "Raw gate diagnostics must not change the decision hash.");
        var raw = Newtonsoft.Json.Linq.JObject.Parse(StateSerializer.SerializeObject(snapshot));
        Assert(!(bool)raw["overworld"]["gates"]["map_matches"] && (string)raw["overworld"]["failedGates"][0] == "map_matches",
            "Raw snapshots retain gate diagnostics after hashing.");
        snapshot.decisionReadiness = "TRANSITIONING";
        Assert(WorldStateReader.ComputeWorldStateHash(snapshot) != hash, "Semantic decision readiness still changes the hash.");
    }

    private static void TestFullMapHiddenPlayer()
    {
        var tiles = new MapTile[2, 1];
        tiles[0, 0] = Blank<MapTile>();
        tiles[0, 0].Info = Blank<TileInfo>();
        tiles[1, 0] = tiles[0, 0];
        var before = new WorldSnapshotDto { sessionId = "s", sceneMode = "overworld",
            overworld = new OverworldMapDto { mapReady = true } };
        var opened = new WorldSnapshotDto { sessionId = "s", sceneMode = "overworld", stateHash = "opened",
            overworld = new OverworldMapDto { fullMapOpen = true, playerX = 0, playerY = 0 } };
        opened.overworld.visibleTiles.Add(new VisibleTileDto { x = 1, y = 0, mapIcon = "marker",
            fastTravelDestination = new MapTravelDestinationDto { x = 1, y = 0 } });
        var mapInput = TestOverworldReadiness(OverworldInputMode.FullMap, "player_visible", "camera_settled");
        Assert(mapInput.Ready && !WorldActionExecutor.PlayerControlLocked(false, true),
            "The hidden and disabled controller must not block close or fast-travel prechecks.");
        Assert(WorldActionExecutor.PlayerControlLocked(false, false), "A disabled controller without the map's stop still blocks input.");

        var open = WorldActionExecutor.VerifyFullMapToggle(before, true, () => mapInput.Ready);
        Assert(!open.customSettleEvaluator(opened, false).done, "Opening must wait for a readable map.");
        var timeout = open.customSettleEvaluator(opened, true);
        Assert(timeout.status == CommandStatus.OutcomeUnknown && timeout.errorCode == "MAP_TOGGLE_UNVERIFIED",
            "An unreadable map at the deadline returns an unverified outcome.");
        opened.overworld.mapReady = WorldStateReader.IsOverworldMapReady(tiles, 0, 0, false, true);
        Assert(open.customSettleEvaluator(opened, false).evidenceType == "MAP_TOGGLED",
            "The opening receipt settles with a readable map and hidden player.");
        WorldStateReader.PopulateOverworldActions(opened, mapInput);
        Assert(opened.decisionReadiness == "READY" && opened.availableWorldActions.Count == 2 &&
            opened.availableWorldActions.Exists(a => a.commandType == "overworld_close_map") &&
            opened.availableWorldActions.Exists(a => a.commandType == "overworld_map_fast_travel"),
            "The full map publishes close and travel even with an empty inventory snapshot.");

        var fieldFrame = new WorldSnapshotDto { sessionId = "s", sceneMode = "overworld", stateHash = "closed",
            overworld = new OverworldMapDto { playerX = 0, playerY = 0 } };
        var arrivalReadiness = TestOverworldReadiness(OverworldInputMode.FieldArrival, "player_visible", "camera_settled");
        var close = WorldActionExecutor.VerifyFullMapToggle(opened, false, () => arrivalReadiness.Ready);
        fieldFrame.overworld.mapReady = WorldStateReader.IsOverworldMapReady(tiles, 0, 0, false);
        WorldStateReader.PopulateOverworldActions(fieldFrame, TestOverworldReadiness(OverworldInputMode.Field, "player_visible"));
        Assert(!fieldFrame.overworld.mapReady && fieldFrame.decisionReadiness == "TRANSITIONING" &&
            fieldFrame.availableWorldActions.Count == 0 && !close.customSettleEvaluator(fieldFrame, false).done,
            "Early map closure must wait for the hidden player to return.");

        arrivalReadiness = TestOverworldReadiness(OverworldInputMode.FieldArrival, "camera_settled");
        fieldFrame.overworld.mapReady = WorldStateReader.IsOverworldMapReady(tiles, 0, 0, true);
        Assert(!close.customSettleEvaluator(fieldFrame, false).done, "Closing must wait for the field camera to settle.");
        arrivalReadiness = TestOverworldReadiness(OverworldInputMode.FieldArrival);
        Assert(close.customSettleEvaluator(fieldFrame, false).evidenceType == "MAP_TOGGLED",
            "Closing settles once the player and camera return.");

        var arrival = new WorldSnapshotDto { sessionId = "s", sceneMode = "overworld",
            overworld = new OverworldMapDto { playerX = 1, playerY = 0 } };
        Func<bool> arrived = () => WorldActionExecutor.TravelArrivalObserved(opened, arrival, 1, 0, true,
            arrivalReadiness.Ready, true);
        arrivalReadiness = TestOverworldReadiness(OverworldInputMode.FieldArrival, "player_visible");
        arrival.overworld.mapReady = WorldStateReader.IsOverworldMapReady(tiles, 1, 0, false);
        Assert(!arrived(), "Arrival waits while the player is still hidden.");
        arrival.overworld.mapReady = WorldStateReader.IsOverworldMapReady(tiles, 1, 0, true);
        arrivalReadiness = TestOverworldReadiness(OverworldInputMode.FieldArrival, "no_travel_pending");
        Assert(!arrived(), "Arrival waits for the native travel coroutine.");
        arrivalReadiness = TestOverworldReadiness(OverworldInputMode.FieldArrival, "camera_settled");
        Assert(!arrived(), "Arrival waits for camera settlement.");
        arrivalReadiness = TestOverworldReadiness(OverworldInputMode.FieldArrival);
        Assert(arrived(), "Arrival is witnessed after native travel, player and camera are settled.");
    }

    private static WorldSnapshotDto MapFrame(OverworldInputMode mode, params string[] blocked)
    {
        var readiness = TestOverworldReadiness(mode, blocked);
        var frame = new WorldSnapshotDto { sessionId = "s", sceneMode = "overworld", stateHash = "map-frame",
            overworld = new OverworldMapDto { fullMapOpen = mode == OverworldInputMode.FullMap, mapReady = true,
                gates = readiness.Gates, failedGates = readiness.FailedGates } };
        return frame;
    }

    private static void AssertMapToggle(WorldSnapshotDto before, WorldSnapshotDto after)
    {
        var toggle = WorldActionExecutor.VerifyFullMapToggle(before, after.overworld.fullMapOpen,
            () => after.overworld.failedGates.Count == 0);
        var receipt = toggle.customSettleEvaluator(after, false);
        Assert(receipt.done && receipt.status == CommandStatus.Succeeded && receipt.evidenceType == "MAP_TOGGLED",
            "The toggle succeeds with a ready destination.");
    }

    private static void TestOpenMapWithMovementLock()
    {
        var locked = MapFrame(OverworldInputMode.Field, "no_movement_lock");
        var readiness = new WorldActionExecutor.OverworldReadiness(OverworldInputMode.Field, locked.overworld.gates);
        var rejection = WorldActionExecutor.RejectFieldTransition(locked, readiness);
        Assert(!readiness.Ready && rejection.errorCode == "FIELD_TRANSITION_PENDING" &&
            rejection.message.EndsWith("failedGates=[no_movement_lock]", StringComparison.Ordinal),
            "Field precheck rejects a locked player.");
        var field = MapFrame(OverworldInputMode.Field);
        var opened = MapFrame(OverworldInputMode.FullMap, "no_movement_lock", "player_visible", "player_rigidbody");
        Assert(opened.overworld.failedGates.Count == 0 && !opened.overworld.gates["no_movement_lock"],
            "Full map keeps the live lock diagnostic without failing a required gate.");
        AssertMapToggle(field, opened);
    }

    private static void TestCloseMapWithMovementLock()
    {
        var opened = MapFrame(OverworldInputMode.FullMap, "no_movement_lock", "player_visible");
        WorldStateReader.PopulateOverworldActions(opened,
            new WorldActionExecutor.OverworldReadiness(OverworldInputMode.FullMap, opened.overworld.gates));
        Assert(opened.availableWorldActions.Exists(a => a.commandType == "overworld_close_map"),
            "FullMap precheck allows close with the movement lock and hidden player.");
        var arrival = TestOverworldReadiness(OverworldInputMode.FieldArrival);
        var toggle = WorldActionExecutor.VerifyFullMapToggle(opened, false, () => arrival.Ready);
        var closed = MapFrame(OverworldInputMode.Field);
        foreach (string gate in new[] { "no_movement_lock", "player_visible", "camera_settled" })
        {
            arrival = TestOverworldReadiness(OverworldInputMode.FieldArrival, gate);
            Assert(!toggle.customSettleEvaluator(closed, false).done, "Closing waits for " + gate);
        }
        arrival = TestOverworldReadiness(OverworldInputMode.FieldArrival);
        Assert(toggle.customSettleEvaluator(closed, false).evidenceType == "MAP_TOGGLED",
            "Closing settles when all arrival gates pass.");
    }

    private static void TestOpenCloseReopenMapWithMovementLock()
    {
        var field = MapFrame(OverworldInputMode.Field);
        var opened = MapFrame(OverworldInputMode.FullMap, "no_movement_lock", "player_visible");
        var closed = MapFrame(OverworldInputMode.FieldArrival);
        var reopened = MapFrame(OverworldInputMode.FullMap, "no_movement_lock", "player_visible");
        AssertMapToggle(field, opened);
        AssertMapToggle(opened, closed);
        AssertMapToggle(closed, reopened);
    }

    private static void TestOpenMapThenFastTravelWithMovementLock()
    {
        var opened = MapFrame(OverworldInputMode.FullMap, "no_movement_lock", "player_visible");
        AssertMapToggle(MapFrame(OverworldInputMode.Field), opened);
        opened.overworld.visibleTiles.Add(new VisibleTileDto { x = 1, y = 0, mapIcon = "marker",
            fastTravelDestination = new MapTravelDestinationDto { x = 1, y = 0 } });
        var mapInput = new WorldActionExecutor.OverworldReadiness(OverworldInputMode.FullMap, opened.overworld.gates);
        WorldStateReader.PopulateOverworldActions(opened, mapInput);
        Assert(mapInput.Ready && opened.availableWorldActions.Exists(a => a.commandType == "overworld_map_fast_travel"),
            "FullMap precheck allows fast travel with the movement lock and hidden player.");
        var arrival = MapFrame(OverworldInputMode.FieldArrival);
        arrival.overworld.playerX = 1;
        arrival.overworld.playerY = 0;
        var readiness = TestOverworldReadiness(OverworldInputMode.FieldArrival);
        Func<bool, bool> arrived = landed => WorldActionExecutor.TravelArrivalObserved(opened, arrival, 1, 0, true,
            readiness.Ready, landed);
        Assert(!arrived(false), "Travel waits for the physical landing even at the destination coordinates.");
        foreach (string gate in new[] { "no_movement_lock", "player_visible", "camera_settled" })
        {
            readiness = TestOverworldReadiness(OverworldInputMode.FieldArrival, gate);
            Assert(!arrived(true), "Travel waits for " + gate);
        }
        readiness = TestOverworldReadiness(OverworldInputMode.FieldArrival);
        Assert(arrived(true), "Travel settles when all arrival gates pass and the player has landed.");
    }

    private static void TestFastTravelAfterDefaultWindow(bool lands)
    {
        var opened = FrameSnapshot("overworld", 3, 8);
        opened.overworld.fullMapOpen = true;
        var landed = FrameSnapshot("overworld", 8, 6);
        landed.overworld.mapReady = true;
        var readiness = TestOverworldReadiness(OverworldInputMode.FieldArrival, "camera_settled");
        float? distanceSquared = null;
        using (var h = new WorldFrameHarness("overworld_map_fast_travel", before =>
            WorldActionExecutor.VerifyTravelArrival(before, 8, 6, "Full map fast travel",
                "MAP_FAST_TRAVEL_ARRIVED", "MAP_FAST_TRAVEL_UNVERIFIED", () => true, () => true,
                () => readiness, () => distanceSquared), opened, settleBudgetMs: 2000))
        {
            h.Tick(1, 0);
            h.Snapshot = landed;
            h.Tick(2, 2200);
            Assert(h.Commands.IsActionInFlight, "the two-second default does not end an in-progress travel");
            if (lands)
            {
                readiness = TestOverworldReadiness(OverworldInputMode.FieldArrival);
                distanceSquared = 0.04f; // 0.2 world units from the exact native landing point.
                h.Tick(3, 2600);
                Assert(h.Commands.IsActionInFlight, "travel waits for a second settled frame");
                h.Tick(4, 2800);
                var receipt = h.Receipt();
                Assert(h.HttpStatus == 200 && receipt.ok &&
                    receipt.verification.evidenceType == "MAP_FAST_TRAVEL_ARRIVED" &&
                    receipt.verification.diffSummary.Contains("totalMs=2800"),
                    "delayed travel with a small physical nudge has a confirmed arrival receipt");
            }
            else
            {
                distanceSquared = 1f;
                h.Tick(3, 15000);
                var receipt = h.Receipt();
                var questions = receipt.verification.openQuestions;
                Assert(h.HttpStatus == 500 && receipt.errorCode == "MAP_FAST_TRAVEL_UNVERIFIED" &&
                    questions.Contains("sameField=True") && questions.Contains("failedGates=[camera_settled]") &&
                    questions.Contains("playerPos=(8,6) expected=(8,6)") &&
                    questions.Contains("landingDistance=1.000 max=0.5") && questions.Contains("settledFrames=0/2"),
                    "a true arrival timeout reports the exact last position, distance, gates and settled frames");
            }
        }
    }

    private static void TestTravelHandoff(string scene, bool success, string fault = "")
    {
        var before = FrameSnapshot(fault == "existing" ? scene : "overworld", 10, 12);
        before.overworld.fullMapOpen = true;
        before.runMeta = new RunMetaDto { stageKey = "Stage2_1", stageNum = 2 };
        var after = FrameSnapshot(scene, 10, 12);
        after.sequence = before.sequence + 1;
        after.runMeta = new RunMetaDto { stageKey = fault == "stage" ? "Stage2_2" : "Stage2_1", stageNum = 2 };
        if (fault == "session") after.sessionId = "another";
        if (scene == "overworld") after.overworld.fullMapOpen = true;
        else after.overworld = null;
        after.availableWorldActions.Add(new WorldActionDto { commandType = "world_cancel_ui", enabled = fault != "disabled" });
        using (var h = new WorldFrameHarness("overworld_map_fast_travel", origin =>
            WorldActionExecutor.VerifyTravelArrival(origin, 8, 7, "Full map fast travel", "MAP_FAST_TRAVEL_ARRIVED",
                "MAP_FAST_TRAVEL_UNVERIFIED", () => fault != "unexecuted", () => fault != "field", () => null, () => null), before))
        {
            h.Tick(1, 0);
            h.Snapshot = after;
            h.Tick(2, 200);
            if (!success) h.Tick(3, 15000);
            var receipt = h.Receipt();
            Assert(success ? h.HttpStatus == 200 && receipt.status == CommandStatus.Succeeded &&
                receipt.verification.evidenceType == (scene == "battle" ? "MAP_FAST_TRAVEL_BATTLE_STARTED" :
                "MAP_FAST_TRAVEL_INTERACTION_OPENED") : h.HttpStatus == 500 && receipt.errorCode == "MAP_FAST_TRAVEL_UNVERIFIED",
                scene + " / " + fault);
        }
    }

    private static void TestCloseMapAfterDefaultWindow()
    {
        var opened = FrameSnapshot("overworld", 8, 6);
        opened.overworld.fullMapOpen = true;
        var closed = FrameSnapshot("overworld", 8, 6);
        closed.overworld.mapReady = true;
        bool inputReady = false;
        using (var h = new WorldFrameHarness("overworld_close_map",
            before => WorldActionExecutor.VerifyFullMapToggle(before, false, () => inputReady),
            opened, settleBudgetMs: 2000))
        {
            h.Tick(1, 0);
            h.Snapshot = closed;
            h.Tick(2, 2200);
            Assert(h.Commands.IsActionInFlight, "closing keeps waiting for the field camera past the default budget");
            inputReady = true;
            h.Tick(3, 2600);
            var receipt = h.Receipt();
            Assert(h.HttpStatus == 200 && receipt.verification.evidenceType == "MAP_TOGGLED",
                "close_map succeeds when the field camera settles within the request budget");
        }
    }

    private static void TestDirectionalWalkCrossesNativeTiles()
    {
        var stage = Blank<StageSystem>();
        var start = new MapTile { Info = new TileInfo { Pos = new Vector2(3, 6), Type = new TileTypes.Road() } };
        var next = new MapTile { Info = new TileInfo { Pos = new Vector2(4, 6), Type = new TileTypes.Road() } };
        var far = new MapTile { Info = new TileInfo { Pos = new Vector2(6, 6), Type = new TileTypes.Road() } };
        var fog = new MapTile { Info = new TileInfo { Pos = new Vector2(5, 6), Type = new TileTypes.Road { FogWall = true } } };
        var entries = new List<Vector2>();
        stage.PlayerPos = start.Pos;
        Action<Vector2> enter = position =>
        {
            stage.PlayerPos = position;
            entries.Add(position);
        };

        // Feed the entrance overlaps from successive fixed steps. The native callback was missed,
        // so a later sample is outside the radius-one lookup around StageSystem.PlayerPos.
        WorldActionExecutor.SyncDirectionalTile(stage.PlayerPos, new[] { start, next }, enter);
        WorldActionExecutor.SyncDirectionalTile(stage.PlayerPos, new[] { next }, enter);
        Assert(stage.PlayerPos.x == 4 && stage.PlayerPos.y == 6, "the first crossing updates the published grid source");
        WorldActionExecutor.SyncDirectionalTile(stage.PlayerPos, new[] { fog }, enter);
        WorldActionExecutor.SyncDirectionalTile(stage.PlayerPos, new MapTile[0], enter);
        WorldActionExecutor.SyncDirectionalTile(stage.PlayerPos, new[] { far }, enter);
        WorldActionExecutor.SyncDirectionalTile(stage.PlayerPos, new[] { far }, enter);
        Assert(stage.PlayerPos.x == 6 && stage.PlayerPos.y == 6 && entries.Count == 2 &&
            entries[0].x == 4 && entries[1].x == 6,
            "missed contacts recover from actual native entrance overlaps without entering fog or repeating tile effects");
    }

    private static void TestDirectionalWallHashDrift(string stopReason, string expectedError, bool sameTile)
    {
        var start = FrameSnapshot("overworld", 7, 6);
        start.overworld.stageKey = "Stage2_1";
        var end = FrameSnapshot("overworld", sameTile ? 7 : 8, 6);
        end.overworld.stageKey = "Stage2_1";
        start.overworld.worldX = end.overworld.worldX = 12f;
        start.overworld.worldY = end.overworld.worldY = 34f;
        end.stateHash = "drifted-world";
        var job = new WorldActionExecutor.LocomotionJob(1000);
        using (var h = new WorldFrameHarness("overworld_move_direction", before =>
        {
            var trigger = WorldActionExecutor.WorldTriggerResult.WithLocomotion(before, job);
            trigger.frameSignal = () => job.Completed;
            return trigger;
        }, start))
        {
            h.Tick(1, 0);
            var reason = WorldActionExecutor.DirectionalWalkNoMovementReason(stopReason, true, true, 0f);
            Assert(reason != null, "the stationary uninterrupted physics stop is a locomotion rejection");
            job.Complete(false, false, "dist=0.00 stopReason=" + stopReason, reason, 409);
            h.Snapshot = end;
            h.Tick(2, 250);
            var receipt = h.Receipt();
            Assert(receipt.errorCode == expectedError && (sameTile
                ? h.HttpStatus == 409 && receipt.status == CommandStatus.Rejected
                : h.HttpStatus == 500 && receipt.status == CommandStatus.OutcomeUnknown),
                "hash drift is benign at the same field position, but a tile transition is not");
        }
    }

    private static void TestKingRoomWallReceipt(string scene, float endX, string modal = null, string sd = null, bool swapped = false)
    {
        var start = FrameSnapshot("overworld", 18, 15);
        start.overworld.stageKey = "Stage4";
        start.overworld.worldX = 132.247f;
        start.overworld.worldY = 50.024f;
        var end = FrameSnapshot(scene, 18, 15);
        end.activeUiType = modal;
        end.overworld.stageKey = "Stage4";
        end.overworld.worldX = endX;
        end.overworld.worldY = 50.030f;
        end.stateHash = "13609a1c0f902856";
        if (sd != null)
        {
            start.overworld.stageKey = end.overworld.stageKey = sd;
            start.overworld.playerX = start.overworld.playerY = end.overworld.playerX = end.overworld.playerY = null;
            start.overworld.fieldMapInstance = 12;
            end.overworld.fieldMapInstance = swapped ? 13 : 12;
        }
        var job = new WorldActionExecutor.LocomotionJob(1000);
        using (var h = new WorldFrameHarness("overworld_move_direction", before =>
        {
            var trigger = WorldActionExecutor.WorldTriggerResult.WithLocomotion(before, job);
            trigger.frameSignal = () => job.Completed;
            return trigger;
        }, start))
        {
            h.Tick(1, 0);
            var reason = WorldActionExecutor.DirectionalWalkNoMovementReason("BLOCKED_BY_WALL",
                true, true, 0.024f, 0.007f, sameInteractionTarget: false);
            Assert(reason == "BLOCKED_BY_WALL", "a contact change and sub-threshold jitter cannot mask a stationary wall stall");
            job.Complete(false, false, "dir=W dist=0.01 stopReason=BLOCKED_BY_WALL", reason, 409);
            h.Snapshot = end;
            h.Tick(2, 250);
            var receipt = h.Receipt();
            bool blocked = !swapped && scene == "overworld" && modal == null && endX == 132.245f;
            Assert(h.HttpStatus == (blocked ? 409 : 500) &&
                receipt.status == (blocked ? CommandStatus.Rejected : CommandStatus.OutcomeUnknown) &&
                receipt.errorCode == (blocked ? "BLOCKED_BY_WALL" : "ACTION_EVIDENCE_UNVERIFIED"),
                "stationary world coordinates in the same field are required even when the grid remains (18,15)");
        }
    }

    private static void TestDirectionalWallPhysicsGuards()
    {
        Assert(WorldActionExecutor.DirectionalWalkNoMovementReason("BLOCKED_BY_WALL", true, false, 0f) == null,
            "battle, modal, movement lock or field change invalidates the stall");
        Assert(WorldActionExecutor.DirectionalWalkNoMovementReason("BLOCKED_BY_WALL", true, true, 0.12f, 0f) == null,
            "moving away and returning cannot prove a zero-progress stall");
        Assert(WorldActionExecutor.DirectionalWalkNoMovementReason("BLOCKED_BY_WALL", true, true, 0.025f, 0.024f) == null,
            "a measurable endpoint displacement cannot be rejected as stationary");
    }

    private static void TestGuardEncounter()
    {
        object source = new object(), previous = new object(), next = new object();
        var battle = FrameSnapshot("battle");
        battle.sessionId = "run";
        battle.sequence = 9194;
        var probe = new WorldActionExecutor.GuardEncounter("run", 9154, source, previous);
        for (int mask = 0; mask < 31; mask++)
        {
            probe.Returned((mask & 1) != 0 ? source : new object(), (mask & 2) != 0, (mask & 4) != 0,
                (mask & 8) != 0, (mask & 16) != 0);
            Assert(!probe.Matches(battle, true, next), "Unbound dispatch or missing start edge " + mask);
        }
        probe.Returned(source, true, true, true, true);
        Assert(!probe.Matches(battle, false, next), "Tile or run replaced.");
        Assert(!probe.Matches(battle, true, previous), "Existing battle.");
        Assert(!probe.Matches(battle, true, null), "Missing battle.");
        battle.sessionId = "other";
        Assert(!probe.Matches(battle, true, next), "Different session.");
        battle.sessionId = "run";
        battle.sequence = 9154;
        Assert(!probe.Matches(battle, true, next), "Old snapshot.");
        battle.sequence++;
        battle.sceneMode = "overworld";
        Assert(!probe.Matches(battle, true, next), "Dispatch alone is not arrival.");
        battle.sceneMode = "battle";
        Assert(probe.ObserveBattle(next) && !probe.ObserveBattle(new object()), "Bind the first active battle.");
        Assert(probe.Matches(battle, true, next), "First new battle after start flag cleared.");
        Assert(!probe.Matches(battle, true, new object()), "Unrelated subsequent encounter.");
    }

    private static void TestTileEventOpeningDelayedDialogue()
    {
        var source = FrameSnapshot("overworld", 9, 3);
        var dialogue = FrameSnapshot("dialogue");
        dialogue.dialogue = new DialogueStateDto();
        var conversation = new object();
        object foreground = null;
        bool dispatched = false;
        var job = new WorldActionExecutor.LocomotionJob(3000);
        Func<bool> boundDialogue = () =>
            WorldActionExecutor.IsBoundEventDialogue(null, foreground, dispatched, null);
        using (var h = new WorldFrameHarness("overworld_interact_tile", before =>
        {
            var trigger = WorldActionExecutor.WorldTriggerResult.WithLocomotion(before, job);
            trigger.frameSignal = () => boundDialogue() ? foreground : null;
            trigger.customSettleEvaluator = (latest, deadline) =>
                WorldActionExecutor.EvaluateBoundEventOpening(latest, false, false, false, false,
                    boundDialogue(), deadline, "World Event (9,2)", tileInteraction: true);
            return trigger;
        }, source))
        {
            h.Tick(1, 0);
            job.Complete(true, false, "World Event (9,2)");
            foreground = new object();
            h.Snapshot = dialogue;
            h.Tick(2, 250);
            Assert(h.Captures == 1, "a foreground dialogue without the selected tile dispatch is not evidence");
            foreground = null;
            h.Snapshot = source;
            dispatched = true;
            h.Tick(3, 500);
            Assert(h.Captures == 1 && h.Commands.IsActionInFlight, "dispatch can precede dialogue activation");
            foreground = conversation;
            h.Snapshot = dialogue;
            h.Tick(4, 2600);
            var receipt = h.Receipt();
            Assert(h.HttpStatus == 200 && receipt.ok && receipt.verification.evidenceType == "TILE_EVENT_OPENED" &&
                receipt.worldSnapshot.sceneMode == "dialogue", "the delayed, bound dialogue confirms the tile interaction");
        }
    }

    private static void TestFrameGraveyardChoice()
    {
        string curse = GameDataEditor.GDEItemKeys.Skill_S_LucyCurse_Late;
        var lucy = new List<string> { "draw", "draw", "existing_curse" };
        var run = Blank<TempSaveData>();
        run.LucySkills = lucy;
        var learned = WorldActionExecutor.LucyChoice(run, null, curse);
        bool originalClosed = false, goldReward = false, eventFinished = false;
        using (var h = new WorldFrameHarness("world_select_skill", before =>
            WorldActionExecutor.VerifyNativeChoice(before, "RE_Gardencemetery.LucySkillAdd", "GRAVEYARD_CURSE_AND_REWARD",
                () => originalClosed, () => learned() && goldReward && eventFinished)))
        {
            h.Tick(1, 10);
            lucy.Add(curse);
            h.Tick(2, 20);
            Assert(h.Commands.IsActionInFlight, "exact curse while original selector is open must wait");
            originalClosed = true;
            goldReward = true;
            h.Tick(3, 30);
            Assert(h.Commands.IsActionInFlight, "reward before event completion must wait");
            eventFinished = true;
            lucy.Add("unrelated");
            h.Tick(4, 40);
            Assert(h.Commands.IsActionInFlight, "one correct addition alongside unrelated drift is insufficient");
            lucy.Remove("unrelated");
            run.LucySkills = lucy.ToList();
            h.Tick(5, 50);
            Assert(h.Commands.IsActionInFlight, "an unrelated list cannot supply the selected skill evidence");
            run.LucySkills = lucy;
            h.Tick(6, 60);
            var receipt = h.Receipt();
            Assert(h.Triggers == 1 && receipt.ok && receipt.verification.evidenceType == "GRAVEYARD_CURSE_AND_REWARD",
                "the frame with all bound evidence completes the command exactly once");
        }
    }

    private static void TestNativeChoiceDeltaAndCancellation()
    {
        var baseline = new[] { "selected", "retained", "selected" };
        Assert(WorldActionExecutor.ExactChoiceDelta(baseline, new[] { "retained", "selected" }, "selected", null),
            "forgetting removes exactly one selected duplicate");
        Assert(WorldActionExecutor.ExactChoiceDelta(baseline, new[] { "retained", "selected", "offered" }, "selected", "offered"),
            "replacement drops the chosen skill and appends the bound offer");
        Assert(!WorldActionExecutor.ExactChoiceDelta(baseline, new[] { "selected", "selected", "offered" }, "selected", "offered"),
            "removing the wrong skill cannot verify a replacement");
        Assert(!WorldActionExecutor.ExactChoiceDelta(baseline, new[] { "retained", "selected", "foreign" }, "selected", "offered"),
            "a different reward skill cannot verify the selected replacement");

        var before = FrameSnapshot("select_skill");
        var differentSession = FrameSnapshot("select_skill");
        differentSession.sessionId = "foreign";
        bool originalClosed = false;
        var cancel = WorldActionExecutor.VerifyNativeChoice(before, "SelectSkillList.BackUI", "UI_CANCELLED",
            () => originalClosed, () => true, reversible: true);
        Assert(!cancel.customSettleEvaluator(before, false).done, "the original window is still open");
        Assert(!cancel.customSettleEvaluator(before, true).ok, "an open original window expires without success");
        originalClosed = true;
        Assert(!cancel.customSettleEvaluator(differentSession, false).done, "another session cannot supply cancellation evidence");
        var decision = cancel.customSettleEvaluator(before, false);
        Assert(decision.ok && decision.evidenceType == "UI_CANCELLED" && decision.riskTier == "REVERSIBLE",
            "closure belongs to the original window even if a same-type selector is visible");
    }

    private static void TestNativeForgetBindsCopiedCard()
    {
        var seed = typeof(CharInfoSkillData).GetField("_Seed", BindingFlags.Instance | BindingFlags.NonPublic);
        var selected = Blank<CharInfoSkillData>();
        var visibleCopy = Blank<CharInfoSkillData>();
        var other = Blank<CharInfoSkillData>();
        seed.SetValue(selected, 7);
        seed.SetValue(visibleCopy, 7);
        seed.SetValue(other, 8);
        var owner = Blank<Character>();
        owner.SkillDatas = new List<CharInfoSkillData> { selected, other };
        var run = Blank<TempSaveData>();
        run.Party = new List<Character> { owner };
        var forgotten = WorldActionExecutor.PartySkillEdit(run, owner, visibleCopy, false);
        Assert(forgotten != null && !forgotten(), "the rendered clone binds to its saved seed before removal");
        owner.SkillDatas.RemoveAt(1);
        Assert(!forgotten(), "removing another same-key copy does not settle");
        owner.SkillDatas[0] = other;
        Assert(forgotten(), "the original recipient lost the exact selected copy");
        run.Party.Clear();
        Assert(!forgotten(), "an owner no longer in the bound party cannot settle");
    }

    private static void TestFrameNativeItemChoice()
    {
        bool closed = false, deliveredSelectedItem = false;
        using (var h = new WorldFrameHarness("world_select_item", before =>
            WorldActionExecutor.VerifyNativeChoice(before, "UseItem.DLC_Ticket.AddToSave", "DLC_TICKET_ITEM_CHOSEN",
                () => closed, () => deliveredSelectedItem)))
        {
            h.Tick(1, 10);
            closed = true;
            h.Tick(2, 20);
            Assert(h.Commands.IsActionInFlight, "item chooser closure alone cannot verify delivery");
            deliveredSelectedItem = true;
            h.Tick(3, 30);
            var receipt = h.Receipt();
            Assert(h.Triggers == 1 && receipt.ok && receipt.verification.evidenceType == "DLC_TICKET_ITEM_CHOSEN",
                "world_select_item waits for the callback evidence on the frame engine");
        }
    }

    private static CommandResultDto DispatchBattleFixture(CommandRequest request, DecisionSnapshotDto before,
        BattleEntityRegistry registry, int expectedHttp, string expectedCode,
        Func<CommandExecutor, CommandExecutor.ExecutionTracker, CommandExecutor.TriggerOutcome> trigger = null)
    {
        var dispatcher = new MainThreadDispatcher();
        CommandExecutor commands = null;
        Func<CommandRequest, bool, int, int, CommandExecutor.ExecutionTracker, CommandExecutor.TriggerOutcome> invoke = null;
        if (trigger != null)
            invoke = (r, play, ms, frames, tracker) => trigger(commands, tracker);
        commands = new CommandExecutor(dispatcher, registry, new BattleActionGate(), new ActionEnumerator(registry),
            new CommandHistoryStore(null), (ms, frames) => before, null, invoke, 2000, 10);
        using (var stop = new ManualResetEventSlim(false))
        {
            var thread = new Thread(() => { while (!stop.IsSet) { dispatcher.Drain(); Thread.Sleep(1); } });
            thread.Start();
            try
            {
                int http;
                var result = commands.Execute(request, CancellationToken.None, out http);
                Assert(http == expectedHttp && result.errorCode == expectedCode && !result.ok && !result.retryable &&
                    !result.retryRequiresNewCommandId, request.commandType + " expected " + expectedCode +
                    ", got " + http + " " + result.errorCode + " " + result.errorMessage);
                if (trigger == null)
                    Assert(result.status == CommandStatus.Rejected && result.executionStage == ExecutionStage.Validating,
                        "must stop before any native action: " + expectedCode);
                else
                {
                    Assert(result.status == CommandStatus.OutcomeUnknown && result.executionStage == ExecutionStage.SideEffectPossible,
                        "cleanup cannot make the command retryable");
                    var replay = commands.Execute(request, CancellationToken.None, out http);
                    Assert(replay.duplicate && replay.status == result.status && replay.errorCode == expectedCode &&
                        !replay.retryable, "replay must preserve the indeterminate outcome");
                }
                return result;
            }
            finally { stop.Set(); thread.Join(); }
        }
    }

    private static void TestBattleTargetFields()
    {
        var before = MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 });
        var card = before.availableActions.cards[0];
        var fixedAbility = new AvailableFixedAbilityDto { actorId = "ally_1", supported = true, valid = true, feasible = true };
        before.availableActions.fixedAbilities.Add(fixedAbility);
        var item = new BattleItemDto { itemIndex = 0, instanceId = 7 };
        before.state.battleItems = new BattleItemInventoryDto { active = new List<BattleItemDto> { item } };
        // No native entities are registered. Legal shapes pass through to the live identity checks.
        Action<string, CommandPayload, int, string> check = (command, payload, http, code) =>
        {
            var request = PlayReq("fields", 1);
            request.commandType = command;
            request.payload = payload;
            DispatchBattleFixture(request, before, new BattleEntityRegistry(), http, code);
        };
        var actor = new CommandPayload { cardInstanceId = 1, targetActorId = "enemy_1" };
        var hand = new CommandPayload { cardInstanceId = 1, targetCardInstanceId = 2 };
        var both = new CommandPayload { cardInstanceId = 1, targetActorId = "enemy_1", targetCardInstanceId = 2 };
        card.targetMode = fixedAbility.targetMode = ActionEnumerator.TargetModeNoTargetImmediate;
        check("play_card", actor, 400, "UNEXPECTED_TARGET");
        check("play_card", hand, 400, "UNEXPECTED_TARGET_CARD");
        check("play_card", new CommandPayload { cardInstanceId = 1, targetActorId = "" }, 400, "UNEXPECTED_TARGET");
        check("play_card", new CommandPayload { cardInstanceId = 1 }, 409, "CARD_INSTANCE_STALE");
        var fixedActor = new CommandPayload { actorId = "ally_1", targetActorId = "enemy_1" };
        check("use_fixed_ability", fixedActor, 400, "UNEXPECTED_TARGET");
        check("use_fixed_ability", new CommandPayload { actorId = "ally_1", cardInstanceId = 1 }, 400, "UNEXPECTED_TARGET");
        foreach (string mode in new[] { ActionEnumerator.TargetModeNoTargetConfirm, ActionEnumerator.TargetModeSingleChar })
        {
            card.targetMode = fixedAbility.targetMode = mode;
            check("play_card", both, 400, "UNEXPECTED_TARGET_CARD");
            check("play_card", actor, 409, "CARD_INSTANCE_STALE");
            check("use_fixed_ability", new CommandPayload { actorId = "ally_1", targetCardInstanceId = 2 },
                400, "UNEXPECTED_TARGET_CARD");
            check("use_fixed_ability", fixedActor, 409, "ACTOR_NOT_FOUND");
        }
        Assert(CommandExecutor.ConfirmationAnchor(card.validTargetIds, null) == "enemy_1" &&
            CommandExecutor.ConfirmationAnchor(card.validTargetIds, "enemy_1") == "enemy_1" &&
            CommandExecutor.ConfirmationAnchor(card.validTargetIds, "") == null &&
            CommandExecutor.ConfirmationAnchor(card.validTargetIds, "other") == null, "only omitted anchors default");
        card.targetMode = ActionEnumerator.TargetModeSingleHandCard;
        card.candidateCardInstanceIds = new List<int> { 2 };
        check("play_card", both, 400, "UNEXPECTED_TARGET");
        check("play_card", hand, 409, "CARD_INSTANCE_STALE");
        Assert(CommandExecutor.PublishedHandTarget(card, hand, before.state) &&
            !CommandExecutor.PublishedHandTarget(card, both, before.state), "hand target is exclusive");

        foreach (string key in new[] { "Misc", "allskill", "all_ally", "enemy", "skill" })
        {
            item.targetTypeKey = key;
            check("use_battle_item", new CommandPayload { targetCardInstanceId = 2 }, 400, "UNEXPECTED_BATTLE_ITEM_TARGET");
            check("use_battle_item", actor, 400, "UNEXPECTED_BATTLE_ITEM_TARGET");
            var legal = new CommandPayload();
            if (key == "enemy") legal.targetActorId = "enemy_1";
            else if (key == "skill") legal.cardInstanceId = 2;
            else
            {
                check("use_battle_item", new CommandPayload { targetActorId = "ally_1" }, 400, "UNEXPECTED_BATTLE_ITEM_TARGET");
                check("use_battle_item", new CommandPayload { cardInstanceId = 2 }, 400, "UNEXPECTED_BATTLE_ITEM_TARGET");
            }
            check("use_battle_item", legal, 409, "BATTLE_ITEM_UNAVAILABLE");
        }
        foreach (string command in new[] { "wait_turn", "end_turn", "select_modal_skill", "exchange_card" })
            check(command, hand, 400, "UNEXPECTED_TARGET_CARD");
    }

    private static T BattleFixtureObject<T>(int id) where T : UnityEngine.Object
    {
        var value = Blank<T>();
        typeof(UnityEngine.Object).GetField("m_CachedPtr", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(value, new IntPtr(id));
        return value;
    }

    private static Skill BattleFixtureSkill(string targetKey)
    {
        var type = Blank<GameDataEditor.GDEs_targettypeData>();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        type.GetType().GetField("_key", flags).SetValue(type, targetKey);
        var data = NewSacrificeTestSkill("test-play", 1).SkillInfo;
        data.GetType().GetField("_Target", flags).SetValue(data, type);
        var skill = new Skill { MySkill = data, Master = BattleFixtureObject<BattleAlly>(2),
            MyButton = BattleFixtureObject<SkillButton>(3), AllExtendeds = new List<Skill_Extended>() };
        skill.MyButton.Myskill = skill;
        skill.MyButton.interactable = true;
        return skill;
    }

    private sealed class TargetValidationProbe : Skill_Extended
    {
        internal int calls;
        public override bool TargetSelectExcept(BattleChar target) { calls++; return false; }
    }

    private static void TestActorTargetDispatch()
    {
        var previous = BattleSystem.instance;
        try
        {
            foreach (string key in new[] { "ally", "all_ally" })
            foreach (bool fixedAbility in new[] { false, true })
            {
                var registry = new BattleEntityRegistry();
                var battle = BattleSystem.instance = BattleFixtureObject<BattleSystem>(1);
                battle.AllyTeam = Blank<BattleTeam>();
                battle.CastSkills = new List<CastingSkill>();
                var skill = BattleFixtureSkill(key);
                var probe = new TargetValidationProbe();
                skill.AllExtendeds.Add(probe);
                skill.Counting = 1;
                skill.BasicSkill = fixedAbility;
                battle.AllyTeam.Skills = new List<Skill> { skill };
                var ally = (BattleAlly)skill.Master;
                ally.IsLucy = true; // GetStat uses the cached stat without Unity's frame clock.
                ally.Info = Blank<Character>();
                ally.Info.Ally = true;
                ally.Info.G_get_stat = Blank<Stat>();
                ally.MyBasicSkill = BattleFixtureObject<BasicSkill>(4);
                ally.MyBasicSkill.buttonData = skill;
                ally.MyBasicSkill.interactable = true;
                string actorId = registry.GetOrAssignActorId(ally, false);
                int id = registry.GetOrAssignSkillId(skill);
                var before = MakeSnap(100, "h100", true, "READY", new List<int> { id });
                var card = before.availableActions.cards.Single();
                card.targetTypeKey = key;
                card.targetMode = ActionEnumerator.ClassifyTargetMode(key);
                card.validTargetIds = new List<string> { actorId };
                before.availableActions.fixedAbilities.Add(new AvailableFixedAbilityDto { actorId = actorId,
                    supported = true, valid = true, feasible = true, targetMode = card.targetMode,
                    targetTypeKey = key, validTargetIds = card.validTargetIds });
                var request = PlayReq("actor-target", id);
                if (fixedAbility)
                {
                    request.commandType = "use_fixed_ability";
                    request.payload = new CommandPayload { actorId = actorId };
                }
                request.payload.targetActorId = actorId;
                request.payload.targetCardInstanceId = 2;
                DispatchBattleFixture(request, before, registry, 400, "UNEXPECTED_TARGET_CARD");
                Assert(probe.calls == 0, "redundant fields must not enter native target callbacks");
                request.payload.targetCardInstanceId = null;
                DispatchBattleFixture(request, before, registry, 409,
                    key == "all_ally" ? "NO_VALID_ANCHOR_TARGET" : "TARGET_NOT_SELECTABLE");
                Assert(probe.calls == 0, "unreviewed TargetSelectExcept overrides must be rejected purely");
                skill.AllExtendeds.Remove(probe);
                int checks = 0;
                request.CheckGrant = () => ++checks == 1; // Stop at the last guard before a Unity click.
                DispatchBattleFixture(request, before, registry, 403, "PLAYER_GRANT_REQUIRED");
                Assert(probe.calls == 0 && checks == 2, "legal target passed pure CanSelectTarget");
                request.payload.targetActorId = null;
                checks = 0;
                if (key == "all_ally")
                {
                    DispatchBattleFixture(request, before, registry, 403, "PLAYER_GRANT_REQUIRED");
                    Assert(checks == 2, "omitted confirmation anchor resolves to the published actor");
                }
                else DispatchBattleFixture(request, before, registry, 400, "MISSING_TARGET_ACTOR_ID");
            }
        }
        finally { BattleSystem.instance = previous; }
    }

    private static void TestPlayObserverGate()
    {
        var registry = new BattleEntityRegistry();
        var publisher = new ActionEnumerator(registry);
        var battle = BattleFixtureObject<BattleSystem>(1);
        battle.AllyTeam = Blank<BattleTeam>();
        battle.CastSkills = new List<CastingSkill>();
        var skill = BattleFixtureSkill("Misc");
        battle.AllyTeam.Skills = new List<Skill> { skill };
        int id = registry.GetOrAssignSkillId(skill);
        var before = MakeSnap(100, "h100", true, "READY", new List<int> { id });
        Func<bool, AvailableCardActionDto> publish = ready =>
        {
            var actions = before.availableActions;
            actions.cards.Clear();
            publisher.AddCardActions(actions, battle, before.state, new List<BattleChar>(), ready);
            return actions.Clone().cards.Single();
        };
        bool readyNow = BattleTerminalSettlement.Health().ready;
        Assert(!readyNow, "offline runtime has no installed observer");
        var unavailable = publish(readyNow);
        Assert(unavailable.supported && unavailable.valid && !unavailable.feasible &&
            unavailable.blockedReason == "BATTLE_OBSERVER_DEGRADED" && before.availableActions.canEndTurn &&
            before.availableActions.ready, "only the observer-dependent play becomes infeasible");
        var previous = BattleSystem.instance;
        BattleSystem.instance = battle;
        try
        {
            var request = PlayReq("degraded", id);
            DispatchBattleFixture(request, before, registry, 409, "BATTLE_OBSERVER_DEGRADED");
            var healthy = publish(true);
            Assert(healthy.feasible && healthy.blockedReason == null, "healthy publication remains playable");
            // Even a feasible snapshot cannot bypass the execution-time health check.
            DispatchBattleFixture(request, before, registry, 409, "BATTLE_OBSERVER_DEGRADED");
            skill.Counting = 1;
            Assert(publish(false).feasible, "ordinary counting cards have an independent cast witness");
            int checks = 0;
            request.CheckGrant = () => ++checks == 1;
            DispatchBattleFixture(request, before, registry, 403, "PLAYER_GRANT_REQUIRED");
            Assert(checks == 2, "counting card reached the final write gate without invoking the button");
            before.state.victoryQueue = EndgameSanctuaryActions.KingQueue;
            Assert(publish(false).blockedReason == "BATTLE_OBSERVER_DEGRADED", "scripted plays require bound evidence even when counting");
            before.state.victoryQueue = null;
            battle.CastSkills = null;
            Assert(!publish(false).feasible, "no independent witness without the cast queue");
            before.availableActions.ready = false;
            before.availableActions.readinessReason = "ACTION_WINDOW_CLOSED";
            Assert(publish(false).blockedReason == "ACTION_WINDOW_CLOSED", "existing readiness failure has priority");
        }
        finally { BattleSystem.instance = previous; }
    }

    private static void TestSelectionFault(string command, string fault)
    {
        var previous = BattleSystem.instance;
        var battle = BattleFixtureObject<BattleSystem>(1);
        battle.ActWindow = BattleFixtureObject<BattleActWindow>(2);
        battle.ActWindow.On = true;
        // The getter references Unity animator internal calls. Read the value written by the real setter.
        var on = typeof(BattleActWindow).GetField("_On", BindingFlags.Instance | BindingFlags.NonPublic);
        Func<BattleActWindow, bool> readWindow = window => (bool)on.GetValue(window);
        var caster = BattleFixtureObject<BattleAlly>(3);
        battle.AllyTeam = Blank<BattleTeam>();
        battle.AllyTeam.DummyCharAlly = caster;
        var skill = new Skill { Master = caster, BasicSkill = command == "use_fixed_ability" };
        var item = command == "use_battle_item" ? Blank<Item_Potions>() : null;
        var before = MakeSnap(100, "h100", true, "READY", new List<int> { 1 });
        var request = PlayReq("selection-fault", 1);
        request.commandType = command;
        int opens = 0, clicks = 0, cancels = 0;
        Action open = () =>
        {
            opens++;
            battle.ActionAlly = caster;
            battle.UseingItem = item;
            battle.SelectedSkill = skill;
            battle.TargetSelecting = true;
        };
        Action clear = () =>
        {
            battle.TargetSelecting = false;
            battle.SelectedSkill = null;
            battle.ActionAlly = null;
            battle.UseingItem = null;
        };
        BattleSystem.instance = battle;
        try
        {
            var result = DispatchBattleFixture(request, before, new BattleEntityRegistry(), 504,
                "EXECUTION_EXCEPTION_AFTER_START", (commands, tracker) =>
            {
                var lease = new CommandExecutor.CommandLease(commands, request, 0);
                tracker.SetBeforeSnapshot(before);
                tracker.SetStage(ExecutionStage.SideEffectPossible);
                return commands.RunTargetSelection(lease, before, battle, skill, item,
                    () =>
                    {
                        open();
                        if (fault == "open") throw new InvalidOperationException(fault);
                    },
                    () =>
                    {
                        if (fault == "revalidate") throw new InvalidOperationException(fault);
                        return true;
                    },
                    () =>
                    {
                        clicks++;
                        switch (fault)
                        {
                            case "committed": battle.ActWindow.On = false; break;
                            case "consumed": clear(); break;
                            case "other-battle": BattleSystem.instance = BattleFixtureObject<BattleSystem>(4); break;
                            case "other-turn": battle.TurnNum++; break;
                            case "other-window": battle.ActWindow = BattleFixtureObject<BattleActWindow>(5); battle.ActWindow.On = true; break;
                            case "other-skill": battle.SelectedSkill = new Skill { Master = caster }; break;
                            case "other-caster": battle.ActionAlly = BattleFixtureObject<BattleAlly>(6); break;
                            case "other-item": battle.UseingItem = Blank<Item_Potions>(); break;
                            case "control-lost": commands.InvalidateControl(); break;
                        }
                        throw new InvalidOperationException(fault);
                    },
                    () =>
                    {
                        cancels++;
                        if (fault == "cancel-failed") throw new Exception("secondary failure");
                        clear();
                    }, readWindow);
            });
            bool pending = fault == "open" || fault == "revalidate" || fault == "click" || fault == "cancel-failed";
            Assert(result.errorMessage == fault && opens == 1 && clicks == (fault == "open" || fault == "revalidate" ? 0 : 1)
                && cancels == (pending ? 1 : 0), "original fault and exactly scoped cancellation: " + command + "/" + fault +
                    " open=" + opens + " click=" + clicks + " cancel=" + cancels + " error=" + result.errorMessage);
            if (pending && fault != "cancel-failed")
            {
                Assert(!battle.TargetSelecting && battle.SelectedSkill == null && battle.UseingItem == null,
                    "the same unsubmitted selection is released");
                var commands = new CommandExecutor(new MainThreadDispatcher(), null, null, null, new CommandHistoryStore(null), null, null);
                var lease = new CommandExecutor.CommandLease(commands, request, 0);
                var failure = commands.RunTargetSelection(lease, before, battle, skill, item, open, () => true,
                    () => { clicks++; battle.ActWindow.On = false; clear(); }, () => cancels++, readWindow);
                Assert(failure == null && opens == 2 && cancels == 1, "next selection can commit without cancellation");
            }
        }
        finally { BattleSystem.instance = previous; }
    }

    private static void TestNativeSelectionCommitOrder()
    {
        using (var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(typeof(BattleSystem).Assembly.Location))
        {
            var native = assembly.MainModule.GetType("BattleSystem");
            Func<Mono.Cecil.MethodDefinition, string, int> position = (method, name) =>
                method.Body.Instructions.ToList().FindIndex(i => i.Operand is Mono.Cecil.MemberReference &&
                    ((Mono.Cecil.MemberReference)i.Operand).Name == name);
            var open = native.Methods.Single(m => m.Name == "TargetSelect");
            int selecting = position(open, "TargetSelecting");
            Assert(selecting >= 0 && position(open, "Special_TargetSelectEnable") > selecting,
                "the native extension can throw with selection already open");
            var click = assembly.MainModule.GetType("BattleChar").Methods.Single(m => m.Name == "Click");
            int veto = position(click, "Special_TargetSelectClick");
            Assert(veto >= 0 && position(click, "SkillTargetAdd") > veto, "target callback precedes submission");
            foreach (string target in new[] { "BattleChar", "Skill" })
            {
                var add = native.Methods.Single(m => m.Name == "SkillTargetAdd" && m.Parameters.Count == 1 &&
                    m.Parameters[0].ParameterType.Name == target);
                int close = position(add, "set_On");
                Assert(close > 0 && add.Body.Instructions[close - 1].OpCode == Mono.Cecil.Cil.OpCodes.Ldc_I4_0 &&
                    position(add, "UseSkill") > close && position(add, "CastEnqueue") > close &&
                    position(add, "SkillUseHandBefore") > close, "action window closes before " + target + " execution");
            }
        }
    }

    private static void RegisterSettlementTests()
    {
        Run("P105_BattleTargetFields_RejectExtrasBeforeNativeResolutionAndKeepLegalShapes", TestBattleTargetFields);
        Run("P105_ActorTargets_LegalCardAndFixedAnchorsReachNativeValidationOnlyWhenExclusive", TestActorTargetDispatch);
        Run("P106_PlayObserver_EnumerationAndLiveDispatchRespectIndependentCastWitness", TestPlayObserverGate);
        Run("P108_Selection_NativeCallbackAndCommitOrder", TestNativeSelectionCommitOrder);
        Run("P108_Selection_OpenRevalidateAndConfirmFaultsReleaseOwnedContext", () =>
        {
            TestSelectionFault("play_card", "open");
            TestSelectionFault("use_fixed_ability", "revalidate");
            TestSelectionFault("use_battle_item", "click");
            TestSelectionFault("play_card", "cancel-failed");
        });
        Run("P108_Selection_CommittedForeignAndRevokedContextsAreUntouched", () =>
        {
            foreach (string fault in new[] { "committed", "consumed", "other-battle", "other-turn", "other-window",
                "other-skill", "other-caster", "other-item", "control-lost" })
                TestSelectionFault("use_battle_item", fault);
            TestSelectionFault("play_card", "committed");
            TestSelectionFault("use_fixed_ability", "other-item");
        });
        RegisterHostConcurrencyTests();
        Run("ControlRace_FrameHandbackInvalidatesIntent", TestFrameControlGeneration);
        Run("WalkControl_NoCleanupBeforeFirstWrite", () => TestWalkingInputCleanup(false));
        Run("WalkControl_ReleaseOwnedInputOnce", () => TestWalkingInputCleanup(true));
        Run("WalkControl_HopeDoorDeniedAtInitialContact", () => TestHopeDoorFirstWrite(true));
        Run("WalkControl_HopeDoorTakeoverAfterInitialContact", () => TestHopeDoorFirstWrite(false));
        Run("WalkControl_RegrantBeforeFirstWrite", () => TestWalkControl(false, false, false));
        Run("WalkControl_HumanBeforeArrival", () => TestWalkControl(false, true, false));
        Run("WalkControl_RegrantAfterMovement", () => TestWalkControl(true, false, false));
        Run("WalkControl_HumanAfterMovement", () => TestWalkControl(true, true, false));
        Run("WalkControl_LegacyWalkStopsOnUpdate", () => TestWalkControl(true, false, true));
        Run("WalkControl_LegacyHumanBeforeFirstWrite", () => TestWalkControl(false, true, true));
        Run("WalkControl_LegacyHumanAfterMovement", () => TestWalkControl(true, true, true));
        Run("FrameStall_ResumeCompletesRetainedLease", () => TestFrameStall(false));
        Run("FrameStall_StopCompletesRetainedLease", () => TestFrameStall(true));
        Run("FrameStall_LateLegacyHandoff", TestStallDuringLegacyHandoff);
        Run("Frame_GraveyardRequiresExactCurseClosedSelectorAndCompletedReward", TestFrameGraveyardChoice);
        Run("NativeChoice_ExactRemovalReplacementAndBoundCancel", TestNativeChoiceDeltaAndCancellation);
        Run("NativeChoice_ForgetBindsTheCopiedCardToTheSavedSeed", TestNativeForgetBindsCopiedCard);
        Run("Frame_NativeItemChoiceRequiresBoundDelivery", TestFrameNativeItemChoice);
        Run("Frame_LevelUpSettlesBoundPassiveUnlock", () => TestFrameUpgradePassiveUnlock(true, true));
        Run("Frame_LevelUpRejectsForeignPassiveUnlock", () => TestFrameUpgradePassiveUnlock(false, true));
        Run("Frame_LevelUpPopupDoesNotMaskIncorrectCharge", () => TestFrameUpgradePassiveUnlock(true, false));
        Run("Frame_ForeignPassiveUnlockFreshHashCannotAdvanceOriginalUpgrade",
            () => TestBoundPassiveUnlockDismissal("char_stat", true, true));
        Run("Frame_BoundPassiveUnlockResumesOriginalCharStat",
            () => TestBoundPassiveUnlockDismissal("char_stat", false, true));
        Run("Frame_BoundPassiveUnlockRejectsNewCharStatGeneration",
            () => TestBoundPassiveUnlockDismissal("char_stat", false, false));
        Run("Frame_BoundPassiveUnlockResumesBoundSkillSelection",
            () => TestBoundPassiveUnlockDismissal("select_skill", false, true));
        Run("Frame_BoundPassiveUnlockRejectsForeignSkillSelection",
            () => TestBoundPassiveUnlockDismissal("select_skill", false, false));
        Run("Frame_PassiveUnlockDismissesToCharStat", () => TestFrameDismissPassiveUnlock("char_stat"));
        Run("Frame_PassiveUnlockDismissesToSkillSelection", () => TestFrameDismissPassiveUnlock("select_skill"));
        Run("ItemHubAndTeleport_FrameSettlementEvidence", TestItemHubAndTeleportSettlement);
        Run("NativeTravel_FieldAndCameraReadiness", TestTravelFieldReadiness);
        Run("Overworld_NamedReadinessGateDiagnostics", TestOverworldGateDiagnostics);
        Run("FullMap_HiddenPlayerOpenCloseAndTravel", TestFullMapHiddenPlayer);
        Run("FullMap_OpenWithMovementLock", TestOpenMapWithMovementLock);
        Run("FullMap_CloseWithMovementLock", TestCloseMapWithMovementLock);
        Run("FullMap_OpenCloseReopenWithMovementLock", TestOpenCloseReopenMapWithMovementLock);
        Run("FullMap_OpenThenFastTravelWithMovementLock", TestOpenMapThenFastTravelWithMovementLock);
        foreach (var scene in new[] { "battle", "dialogue", "event", "modal_popup", "reward", "store" })
            Run("FullMap_TravelOpens_" + scene, () => TestTravelHandoff(scene, true));
        foreach (var scene in new[] { "overworld", "field_loading" })
            Run("FullMap_TravelStuck_" + scene, () => TestTravelHandoff(scene, false));
        foreach (var fault in new[] { "existing", "session", "stage", "field", "unexecuted" })
            Run("FullMap_TravelBattleRejected_" + fault, () => TestTravelHandoff("battle", false, fault));
        foreach (var fault in new[] { "existing", "disabled" })
            Run("FullMap_TravelModalRejected_" + fault, () => TestTravelHandoff("modal_popup", false, fault));
        Run("FullMap_TravelSettlesAfterDefaultWindow", () => TestFastTravelAfterDefaultWindow(true));
        Run("FullMap_TravelTimeoutExplainsArrivalConditions", () => TestFastTravelAfterDefaultWindow(false));
        Run("FullMap_CloseSettlesAfterDefaultWindow", TestCloseMapAfterDefaultWindow);
        Run("DirectionalWalk_CrossesNativeTilesAfterMissedContacts", TestDirectionalWalkCrossesNativeTiles);
        Run("DirectionalWalk_WallWithHashDrift", () => TestDirectionalWallHashDrift("BLOCKED_BY_WALL", "BLOCKED_BY_WALL", true));
        Run("DirectionalWalk_CollisionWithHashDrift", () => TestDirectionalWallHashDrift("BLOCKED_BY_COLLISION", "LOCOMOTION_BLOCKED", true));
        Run("DirectionalWalk_WallWithUnexpectedTileChange", () => TestDirectionalWallHashDrift("BLOCKED_BY_WALL", "ACTION_EVIDENCE_UNVERIFIED", false));
        foreach (string sd in new[] { "MasterMap", "MasterMap2" })
        {
            Run(sd + "_NullHexWall409", () => TestKingRoomWallReceipt("overworld", 132.245f, sd: sd));
            Run(sd + "_Moved", () => TestKingRoomWallReceipt("overworld", 132.44f, sd: sd));
            Run(sd + "_Cutscene", () => TestKingRoomWallReceipt("master_cutscene", 132.245f, sd: sd));
            Run(sd + "_Battle", () => TestKingRoomWallReceipt("battle", 132.245f, sd: sd));
            Run(sd + "_ChangedInstance", () => TestKingRoomWallReceipt("overworld", 132.245f, sd: sd, swapped: true));
        }
        Run("DirectionalWalk_KingRoomWallAtLiveCoordinates", () => TestKingRoomWallReceipt("overworld", 132.245f));
        Run("DirectionalWalk_KingRoomWallCannotHideBattle", () => TestKingRoomWallReceipt("battle", 132.245f));
        Run("DirectionalWalk_KingRoomWallCannotHideOverlay", () => TestKingRoomWallReceipt("overworld", 132.245f, "DialogueUI"));
        Run("DirectionalWalk_KingRoomWallCannotHideDisplacement", () => TestKingRoomWallReceipt("overworld", 132.44f));
        Run("DirectionalWalk_WallPhysicsGuards", TestDirectionalWallPhysicsGuards);
        Run("Frame_TileEventOpensDelayedBoundDialogue", TestTileEventOpeningDelayedDialogue);
        Run("Frame_GuardEncounterOutlivesStartFlag", TestGuardEncounter);
        Run("SacrificedKnowledge_VerifiesTheExactVisibleSkillReplacement", TestKnowledgeSacrifice);
        Run("Frame_BloodyMistRequiresLevelCampStateAndBoundCompletion", () => TestFrameBloodyMistApply(true));
        Run("Frame_BloodyMistRejectsAnUnrelatedCompletion", () => TestFrameBloodyMistApply(false));
        Run("BloodyMist_Lv3ClonesUseDefinitionKey", TestBloodyMistClonedOptions);
        Run("BloodyMist_ContinueAcceptsCampOrNewBoundUnlock", TestBloodyMistContinueDestinations);
        Run("BookChoice_LucyCloneUsesPersistedDefinition", () => TestBookChoiceUsesDefinitionKey("Lucy"));
        Run("BookChoice_CharacterCloneUsesPersistedDefinition", () => TestBookChoiceUsesDefinitionKey("Hein"));
        Run("DoubleBattle_PreservesEncounterAndSuppressesFirstWaveVictory", TestDoubleBattleWaveHandoff);
        Run("RedWilderness_OpenPassageOrdinaryWallRejection", TestDirectionalCampWallWithOpenRedWilderness);
        Run("RedWilderness_NativeStageAndVendingEvidence", TestRedWildernessArrivalAndKeyVending);
        Run("BattleBuff_PublicCategoriesExcludeNativeAndHiddenFields", TestVisibleDebuffCategories);
        Run("Frame_NearbyEventQueueDelayLongFrameAndBoundChooser", () => TestFrameEventOpening("overworld_interact_nearby", false));
        Run("Frame_CampTileWalkSettlesReadyStage1_2", () => TestFrameCampExit("overworld_move_tile", false));
        Run("Frame_CampDirectionWalkSettlesReadyStage1_2", () => TestFrameCampExit("overworld_move_direction", false));
        Run("Frame_Stage3CampNormalExitSettlesStage4", () => TestFrameCampExit("overworld_move_tile", true, "Stage3_Camp", "Stage4"));
        Run("Frame_CampExitWaitsDuringLoadingAndMapInitialization", () => TestFrameCampExit("overworld_move_tile", true));
        Run("ClearedBossWalk_WaitsOnlyForTransition", TestClearedBossWalkSettlement);
        Run("CampExit_RequiresBoundDialogue", TestCampExitDialogue);
        Run("Camp_FacilitiesPublishEnabledActionsAndUseFrameSettlement", TestCampFacilityFrameRouting);
        Run("TileTypes_WalkOnlyAndModalReaderExecutorParity", TestWorldTileRouteParity);
        foreach (string scene in new[] { "event", "reward", "select_item", "select_skill", "store", "dialogue", "battle", "overworld", "party_target" })
            Run("Frame_EventOptionSettles_" + scene, () => TestFrameEventOutcome(scene));
        Run("Frame_EventOptionOpensEnforce", () => TestEventWindowOutcome(typeof(UI_Enforce), "enforce"));
        Run("Frame_EventOptionOpensEnforceComplete", () => TestEventWindowOutcome(typeof(UI_EnforceComplete), "enforce_complete"));
        Run("Frame_EventOptionOpensUnlockWindow", () => TestEventWindowOutcome(typeof(UnlockWindow), "modal_popup"));
        Run("Frame_EventOptionOpensTrialOfWisdom", () => TestEventWindowOutcome(typeof(UI_TrialofWisdom), "event_minigame"));
        Run("Frame_EventOptionOpensRoulette", () => TestEventWindowOutcome(typeof(UI_MiniGame_Roulette), "event_minigame"));
        Run("Frame_TeleportTileOffersWalkAndRejectsModalInteraction", TestTeleportTileWalkOnly);
        Run("Frame_TileEventUsesSameBoundChooser", () => TestFrameEventOpening("overworld_interact_tile", false));
        Run("Frame_UnrelatedEventChooserExpiresUnknown", () => TestFrameEventOpening("overworld_interact_nearby", true));
        Run("Frame_EmptyMysticJarOptionIsDisabledAndRejectedBeforeNativeClick", TestEmptyJarOption);
        Run("Equip_PreSwapListeners", TestEquipPreSwapListeners);
        Run("Equip_IteratorBoundCompletion", TestEquipIteratorBoundCompletion);
        Run("Event_FountainRewardOverEvent", TestFountainRewardOverEvent);
        Run("Event_OvenBoundReward", TestOvenBoundReward);
        Run("Event_OnlySlotDependentNativeButtonsAreBlocked", TestStagedItemEventOptions);
        Run("Event_LockedEquipmentCannotStage", TestLockedEventEquipment);
        Run("Event_EquipmentPreflightRespectsIdentification", TestEquipmentEventIdentification);
        Run("FrameEvent_EquipmentOptionApplied", () => TestFrameEquipmentEventOutcome(true));
        Run("FrameEvent_EquipmentOptionNoEffect", () => TestFrameEquipmentEventOutcome(false));
        Run("Frame_EventChooseSettlesAfterOptionTransition", () => TestFrameRandomEvent(false));
        Run("Frame_EventCloseSettlesAfterWindowCloses", () => TestFrameRandomEvent(true));
        Run("Frame_EventOptionNoOpReturnsUnverifiedAtDeadline", () => TestFrameRandomEvent(false, true));
        Run("Frame_BossExitStage12", () => TestBossExitStop(false, false));
        Run("Frame_BossExitStage22AlreadyOnTile", () => TestBossExitStop(true, false));
        Run("Frame_BossExitStillMoving", () => TestBossExitStop(true, true));
        Run("Frame_BossExitMissingBaseline", TestBossExitMissingBaseline);
        Run("Frame_BossExitRejections", TestBossExitRejections);
        Run("Frame_CollisionBeforeTileEventDispatch", () => TestFrameCollision(false, interact: true));
        Run("Frame_CollisionSettlesShortOfTarget", () => TestFrameCollision(false));
        Run("Frame_CollisionSettlesBattleBeforeGridStabilizes", () => TestFrameCollision(false, true));
        Run("Frame_ZeroProgressCollisionIsRejectedWithSettledTile", () => TestFrameCollision(true));
        Run("InventoryModal_StockClassificationAndMissingSource", TestInventoryModalClassifications);
        Run("Frame_ArtifactPouchSettlesNewReadableChooser", () => TestFrameInventoryModal("ArtifactPouch", null,
            false, false, true, "INVENTORY_ITEM_CHOOSER_OPENED"));
        Run("Frame_ItemChooserSupportsDeferredConsumption", () => TestFrameInventoryModal("ArtifactPouch", null,
            true, false, true, "INVENTORY_ITEM_CHOOSER_OPENED"));
        Run("Frame_SpecialPackageSettlesReward", () => TestFrameInventoryModal("Specialpackage", null,
            false, true, true, "INVENTORY_REWARD_OPENED"));
        Run("Frame_DlcTicketSettlesRewardFallback", () => TestFrameInventoryModal("DLC_Ticket", null,
            false, true, true, "INVENTORY_REWARD_OPENED"));
        Run("Frame_ScrollItemSettlesReward", () => TestFrameInventoryModal(null, "Scroll_Item",
            false, true, true, "INVENTORY_REWARD_OPENED"));
        Run("Frame_SkillLockSettlesNonBookChooser", () => TestFrameInventoryModal("SkillLock", null,
            false, false, true, "INVENTORY_SKILL_CHOOSER_OPENED"));
        Run("Frame_ConsumedPouchWithNoBoundChooserExpiresUnknown", () => TestFrameInventoryModal("ArtifactPouch", null,
            false, false, false, null));
        Run("Frame_SkillBookSettlesBoundChooser", () => TestFrameInventory(false, false));
        Run("Frame_FriendshipPouchSettlesBoundWindow", () => TestFrameInventory(true, false));
        Run("Frame_InventoryOwnerMismatchExpiresUnknown", () => TestFrameInventory(true, true));
        Run("Frame_DisconnectCompletesHistoryAndReleasesLeaseOnce", TestFrameLeaseAndDisconnect);
        Run("Frame_QueuedCancellationNeverTriggers", () => TestFrameAdmission(true));
        Run("Frame_QueueDeadlineNeverTriggers", () => TestFrameAdmission(false));
        Run("Frame_DeadlineStopsOutstandingWalkBeforeLeaseRelease", TestFrameDeadlineStopsOutstandingWalk);
        Run("Frame_CompletionContinuationRunsOffFrameOwner", TestFrameCompletionContinuation);
        Run("Frame_TriggeredThenDisabledWithoutMoreTicks", TestFrameDisableStopsActiveWork);
        Run("Frame_TriggerSynchronouslyStops", () => TestFrameSynchronousStop(true));
        Run("Frame_ProbeSynchronouslyStops", () => TestFrameSynchronousStop(false));
        Run("LegacyArk_WalkStopWaitsForTerminalHistory", TestLegacyArkWalkReleaseAfterHistory);
        Run("LegacyArk_Handoff_StopPhysicsFrames_Disable_NoMoreTicks", TestLegacyArkWalkDisableWithoutMoreTicks);
        Run("Frame_NearbyFieldStoreUsesBoundBuyWindow", TestFrameNearbyStore);
        Run("Frame_NearbyUnsupportedTargetsRejectBeforeActivation", TestFrameNearbyRejectsUnsupportedTargets);
        Run("NearbyInteraction_ReaderAndExecutorAgreeOnSupportedTargets", TestNearbyInteractionReaderExecutorParity);

        Run("ArkBedroomDoor_RequiresStableVisibleDestination", TestArkBedroomDoor);
        Run("ArkBedroomDoor_AlignsBeforeCrossingSouthWall", TestBedroomExitApproach);
        Run("ArkPassage_RejectsStoppedWalkBeforeDispatch", TestArkPassageNotInvoked);
        Run("ArkPassage_SuspendedWalkCannotDispatchLate", TestArkPassageSuspendedWalk);
        Run("ArkPassage_NearbyWalkAlsoRejectsBeforeDispatch", TestNearbyPassageNotInvoked);
        Run("ArkPassage_NativeDispatchRemainsUncertainWithoutProof", TestArkPassageDispatchBoundary);
        Run("StageTransition_ModalArrival0010AndSiblings", TestStageModalArrival);
        Run("StageTransition_ParkArrivalReward", TestParkArrivalReward);
        Run("ArkExpedition_RequiresReadyStageAndPreparedParty", TestArkExpedition);
        Run("PreRunReader_OnlyUnlockedCharactersReceiveDetails", TestPreRunCharacterDetails);
        Run("ArkPassage_ReaderAndExecutorShareFieldAndNativeRouteEligibility", TestArkPassageEligibilityParity);
        Run("HopeEastDoor_UsesNativeContactAndAlignment", TestHopeEastDoorContact);
        Run("TempSaveResume_MasterSdUsesFrameSettlement", TestTempSaveResumeToMasterSd);
        Run("TempSaveResume_PostMasterRequiresSameRunAndActiveStory", TestResumePostMasterStory);
        Run("Dialogue_SkipRecordsNativeToggleBeforeReset", TestDialogueToggle);
        Run("Field_PartialHexMapCannotOfferDirectionalWalk", TestInterruptedHexLoad);
        Run("StarterSkillReader_ProjectsOnlyRenderedOptionText", TestStarterSkillReader);
        Run("Settlement_RetriesCancelledBeforeStartUntilVerified", () => TestSettleDispatch(false, false));
        Run("Settlement_DeadlineWithNoDispatchFailsClosed", () => TestSettleDispatch(true, false));
        Run("Settlement_EvaluatorCancellationExceptionFailsClosed", () => TestSettleDispatch(false, true));
        Run("Settlement_StartedLoadPollUsesRemainingBudgetWithoutReexecution", TestStartedLoadPoll);
        Run("Defeat_NoHarmonyReportsDegradedHealth", () =>
        {
            using (var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(typeof(BattleSystem).Assembly.Location))
            {
                var returnArk = assembly.MainModule.GetType("PauseWindow").NestedTypes
                    .Single(t => t.Name == "<ReturnArk>d__31").Methods.Single(m => m.Name == "MoveNext");
                Assert(returnArk.Body.Instructions.Any(i => i.Operand is Mono.Cecil.FieldReference &&
                    ((Mono.Cecil.FieldReference)i.Operand).Name == "GameOverUI"), "native result UI is shared with manual exit");
            }
            BattleTerminalSettlement.Uninstall();
            Assert(!BattleTerminalSettlement.Install(() => 1), "offline build has no Harmony runtime");
            var health = BattleTerminalSettlement.Health();
            Assert(!health.ready && health.mode == "degraded" && health.error.Contains("cannot prove"), "capability unavailable");
            string json = StateSerializer.SerializeObject(new HealthDto { battleTerminalObserver = health });
            var decoded = StateSerializer.DeserializeObject<HealthDto>(json).battleTerminalObserver;
            Assert(!decoded.ready && decoded.mode == "degraded" && decoded.error == health.error, "health wire contract");
        });
        Run("Defeat_CommitTranspilerSurvivesHarmonyPatchInfoRoundtrip", () =>
        {
            // Give the roundtrip its own binding context. The default domain keeps testing
            // the degraded path without probing the compile-time Harmony reference directory.
            var setup = new AppDomainSetup
            {
                ApplicationBase = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..")),
                PrivateBinPath = "offline-tests;offline-test-references"
            };
            var domain = AppDomain.CreateDomain("Harmony PatchInfo roundtrip", null, setup);
            try { domain.DoCallBack(TestCommitTranspilerPatchInfoRoundtrip); }
            finally { AppDomain.Unload(domain); }
        });
        Run("Defeat_MiscQueueAndExecutionRequireTheSameIterator", () =>
        {
            using (var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(typeof(BattleSystem).Assembly.Location))
            {
                var native = assembly.MainModule.GetType("BattleSystem");
                var target = native.Methods.Single(m => m.Name == "TargetSelect");
                var calls = target.Body.Instructions.Select(i => i.Operand as Mono.Cecil.MethodReference)
                    .Where(m => m != null).ToList();
                int force = calls.FindIndex(m => m.Name == "ForceAction");
                Assert(force >= 0 && calls[force + 1].Name == "DelayInput", "native Misc queues the returned iterator");
                var iterator = native.NestedTypes.Single(t => t.Name == "<ForceAction>d__210");
                Assert(iterator.Fields.Any(f => f.Name == "skill" && f.FieldType.Name == "Skill") &&
                    iterator.Fields.Any(f => f.Name == "<>4__this" && f.FieldType.Name == "BattleSystem"), "native iterator ownership fields");
            }
            object queued = new object(), unrelated = new object();
            Assert(BattleTerminalSettlement.OwnsSkillExecution(true, null, null), "synchronous witness");
            Assert(!BattleTerminalSettlement.OwnsSkillExecution(false, queued, null), "enqueue alone proves nothing");
            Assert(BattleTerminalSettlement.OwnsSkillExecution(false, queued, queued), "matching delayed execution");
            Assert(!BattleTerminalSettlement.OwnsSkillExecution(false, queued, unrelated), "unrelated delayed iterator");
            Assert(!BattleTerminalSettlement.OwnsSkillExecution(true, null, unrelated), "unbound iterator on trigger stack");
        });
        Run("Defeat_OutsideGameOverReceipt", () => TestDefeatReceipt(1, true));
        Run("Defeat_OutsideNoGameOverReceipt", () => TestDefeatReceipt(2, true));
        Run("Defeat_PublicationAloneDoesNotEndOutsideSnapshot", () => TestDefeatReceipt(1, false));
        foreach (string command in new[] { "play_card", "end_turn", "wait_turn", "use_fixed_ability", "use_battle_item" })
        foreach (int end in new[] { 1, 2 })
            Run("Defeat_Unloading_" + command + "_" + end, () => TestDefeatReceipt(end, true, command));
        Run("Defeat_PublicationExpiresAndClearsAfterNextCommand", () =>
        {
            var field = typeof(BattleTerminalSettlement).GetField("lastCommitted", BindingFlags.Static | BindingFlags.NonPublic);
            var lease = Activator.CreateInstance(field.FieldType, true);
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            long lifetime = 15 * System.Diagnostics.Stopwatch.Frequency;
            Assert(!BattleTerminalSettlement.PublicationExpired(5, 4 + lifetime), "before deadline");
            Assert(BattleTerminalSettlement.PublicationExpired(5, 5 + lifetime), "at deadline");
            field.FieldType.GetField("terminal", flags).SetValue(lease, new BattleTerminalDto { commandId = "defeat" });
            field.FieldType.GetField("publishedAt", flags).SetValue(lease, System.Diagnostics.Stopwatch.GetTimestamp() - lifetime);
            try
            {
                field.SetValue(null, lease);
                var current = typeof(BattleTerminalSettlement).GetMethod("CurrentPublication", BindingFlags.Static | BindingFlags.NonPublic);
                Assert(current.Invoke(null, new object[] { System.Diagnostics.Stopwatch.GetTimestamp() }) == null &&
                    field.GetValue(null) == null, "outside snapshot expires old receipt");
                field.SetValue(null, lease);
                BattleTerminalSettlement.ClearAfterOtherCommand("defeat");
                Assert(ReferenceEquals(lease, field.GetValue(null)), "defeating command retains its receipt");
                BattleTerminalSettlement.ClearAfterOtherCommand("later");
                Assert(field.GetValue(null) == null, "later command invalidates publication");
            }
            finally { BattleTerminalSettlement.Uninstall(); }
        });
        Run("Settlement_LostEvidenceNeverReturnsOrRecordsSucceeded", () =>
            TestSettlementHistoryFailure("example", "WORLD_SETTLED_HANDOFF", "BATTLE_DEFEAT_SETTLED", "GIFT_ITEMS_CLAIMED", "TEMP_SAVE_RESUMED"));
        Run("Settlement_LostWorldEvidence_camp_anvil_combine", () =>
            TestSettlementHistoryFailure("camp_anvil_combine", "ANVIL_COMBINATION_RESULT_OPENED"));
        Run("Settlement_LostWorldEvidence_relic_install", () =>
            TestSettlementHistoryFailure("relic_install", "RELIC_INSTALLED"));
        Run("Settlement_LostWorldEvidence_world_select_skill", () =>
            TestSettlementHistoryFailure("world_select_skill", "LUCY_SKILL_LEARNED", "PARTY_SKILL_LEARNED"));
        Run("Settlement_LostWorldEvidence_overworld_open_boss_door", () =>
            TestSettlementHistoryFailure("overworld_open_boss_door", "CLEARED_BOSS_DOOR_OPENED"));
        Run("Settlement_LostWorldEvidence_keep_playing_continue", () =>
            TestSettlementHistoryFailure("keep_playing_continue", "TEMP_SAVE_RESUMED"));
        Run("Settlement_LostWorldEvidence_char_stat_level_up", () =>
            TestSettlementHistoryFailure("char_stat_level_up", "UPGRADE_PASSIVE_UNLOCK_ATTRIBUTED", "UPGRADE_MODAL_ATTRIBUTED"));
        Run("Settlement_LostWorldEvidence_char_stat_upgrade_draw", () =>
            TestSettlementHistoryFailure("char_stat_upgrade_draw", "DRAW_NATIVE_STATE"));
        Run("Settlement_LostWorldEvidence_camp_item_select", () =>
            TestSettlementHistoryFailure("camp_item_select", "CAMP_ITEM_CONSUMED"));
        Run("Settlement_LostWorldEvidence_reward_claim_all", () =>
            TestSettlementHistoryFailure("reward_claim_all", "REWARD_CLAIM_VERIFIED", "REWARD_PARTIAL_INVENTORY_FULL", "ANVIL_RELIC_DELIVERED"));
        Run("Settlement_LostWorldEvidence_reward_claim_item", () =>
            TestSettlementHistoryFailure("reward_claim_item", "REWARD_ITEM_CLAIMED", "ANVIL_RELIC_DELIVERED"));
        Run("Settlement_LostWorldEvidence_store_buy_item", () =>
            TestSettlementHistoryFailure("store_buy_item", "STORE_BUY_DELIVERY"));
        Run("Settlement_LostWorldEvidence_camp_next_stage", () =>
            TestSettlementHistoryFailure("camp_next_stage", "CAMP_NEXT_STAGE_ENTERED", "CAMP_EXIT_DIALOGUE_READY"));
        Run("Settlement_LostWorldEvidence_world_cancel_ui", () =>
            TestSettlementHistoryFailure("world_cancel_ui", "PASSIVE_UNLOCK_DISMISSED", "UI_CANCELLED"));
        Run("Settlement_LostWorldEvidence_equip_inventory_item", () =>
            TestSettlementHistoryFailure("equip_inventory_item", "EQUIP_CONSERVATION_FASTPATH", "EQUIP_ASYNC_CONFIRMED"));
        Run("Settlement_LostWorldEvidence_discard_inventory_item", () =>
            TestSettlementHistoryFailure("discard_inventory_item", "INVENTORY_ITEM_DISCARDED"));
        Run("Settlement_LostWorldEvidence_event_take_item", () =>
            TestSettlementHistoryFailure("event_take_item", "EVENT_ITEM_TAKEN"));
        Run("Settlement_LostWorldEvidence_pre_run_set_difficulty", () =>
            TestSettlementHistoryFailure("pre_run_set_difficulty", "PRE_RUN_DIFFICULTY_CHANGED", "ALREADY_SATISFIED"));
        Run("Settlement_LostWorldEvidence_overworld_teleport_tile", () =>
            TestSettlementHistoryFailure("overworld_teleport_tile", "TELEPORT_TILE_ARRIVED"));
        Run("Settlement_LostWorldEvidence_overworld_map_fast_travel", () =>
            TestSettlementHistoryFailure("overworld_map_fast_travel", "MAP_FAST_TRAVEL_ARRIVED"));
        Run("Settlement_LostWorldEvidence_ark_start_run", () =>
            TestSettlementHistoryFailure("ark_start_run", "ARK_STAGE_1_1_CONFIRMED", "ARK_RUN_TRANSITIONED"));
        Run("Settlement_LostWorldEvidence_overworld_next_stage", () =>
            TestSettlementHistoryFailure("overworld_next_stage", "FIELD_NEXT_STAGE_READY"));
        Run("Settlement_LostWorldEvidence_camp_red_wilderness_open", () =>
            TestSettlementHistoryFailure("camp_red_wilderness_open", "RED_WILDERNESS_PASSAGE_OPENED"));
        Run("Settlement_LostWorldEvidence_dialogue_advance", () =>
            TestSettlementHistoryFailure("dialogue_advance", "DIALOGUE_PROGRESSED"));
        Run("Settlement_LostWorldEvidence_ui_click_button", () =>
            TestSettlementHistoryFailure("ui_click_button", "POPUP_BUTTON_TRANSITION"));
        Run("Settlement_LostWorldEvidence_select_button_click", () =>
            TestSettlementHistoryFailure("select_button_click", "SELECT_BUTTON_TRANSITION"));
        Run("Settlement_LostWorldEvidence_endgame_necklace_submit", () =>
            TestSettlementHistoryFailure("endgame_necklace_submit", "NECKLACE_PORTAL_ACTIVATED"));
        Run("Settlement_LostWorldEvidence_endgame_master_portal_enter", () =>
            TestSettlementHistoryFailure("endgame_master_portal_enter", "UNKNOWN_SPACE_ENTERED"));
        Run("Settlement_LostWorldEvidence_endgame_ending_choose", () =>
            TestSettlementHistoryFailure("endgame_ending_choose", "ENDING_CHOICE_ADVANCED"));
        Run("Settlement_LostWorldEvidence_overworld_move_direction", () =>
            TestSettlementHistoryFailure("overworld_move_direction", "TEMP_SAVE_RESUMED", "PROGRAM_MASTER_BATTLE_STARTED"));
        Run("Settlement_LostWorldEvidence_use_inventory_item", () =>
            TestSettlementHistoryFailure("use_inventory_item", "MAPPING_SCROLL_USED", "MAPPING_SCROLL_REVEALED_TILES", "TELEPORT_SCROLL_USED", "TELEPORT_SCROLL_RELOCATED"));
        Run("Settlement_LostWorldEvidence_camp_leave", () =>
            TestSettlementHistoryFailure("camp_leave", "CAMP_LEFT"));
        Run("Settlement_LostBattleEvidence_wait_turn", () =>
            TestSettlementHistoryFailure("wait_turn", "PROGRAM_MASTER_BATTLE_VICTORY", "WAIT_TURN_USED"));
        Run("Settlement_LostWorldEvidence_field_interact_object", () =>
            TestSettlementHistoryFailure("field_interact_object", "ARK_STAGE_1_1_ENTERED", "HUB_OBJECT_INTERACTED"));
        Run("Settlement_LostWorldEvidence_overworld_interact_nearby", () =>
            TestSettlementHistoryFailure("overworld_interact_nearby", "ARK_STAGE_1_1_ENTERED", "ARK_DEPARTURE_HALL_ENTERED"));
        Run("Handoff_OnlyManagerOwnedForegroundCloseOptsIn", () =>
        {
            var commands = WorldActionExecutor.SupportedWorldCommands;
            foreach (string c in commands.Concat(new[] { "unknown_callback", "" }))
                Assert(WorldActionExecutor.AllowsCharStatHandoff(c, true, true) == (c == "char_stat_close" || c == "close_char_stat"), c);
            Assert(!WorldActionExecutor.AllowsCharStatHandoff("char_stat_close", false, true), "wrong manager");
            Assert(!WorldActionExecutor.AllowsCharStatHandoff("close_char_stat", true, false), "wrong foreground");
        });
        Run("Handoff_DistinctFramesReadableStableOwnerAndPosition", () =>
        {
            Assert(!HandoffPresentation.HasContrast(new Color32[20]), "black framebuffer");
            Assert(HandoffPresentation.HasContrast(new[] { new Color32(), new Color32(250, 250, 250, 255) }), "rendered contrast");
            object owner = new object(), other = new object();
            var pos = new Vector3(1, 2, 3);
            var frames = new HandoffStability(0, 4);
            Assert(!frames.Observe(true, owner, pos, 1, 5), "one sample");
            Assert(!frames.Observe(true, owner, pos, 1, 6), "duplicate frame");
            Assert(!frames.Observe(true, other, pos, 2, 7), "owner changed");
            Assert(!frames.Observe(true, other, Vector3.zero, 3, 8), "position changed");
            Assert(!frames.Observe(false, other, Vector3.zero, 4, 9), "black, loading or old window");
            Assert(!frames.Observe(true, null, pos, 5, 10), "bare drift");
            Assert(!frames.Observe(true, owner, pos, 6, 11), "first clear sample");
            Assert(!frames.Observe(true, owner, pos, 7, 11), "duplicate sequence");
            Assert(frames.Observe(true, owner, pos, 8, 12), "stable destination");
        });
        Run("Gift_NativeSingleAndListInstantiateDirectEntryRows", TestGiftNativeRows);
        Run("Gift_PouchOpenRequiresConsumptionAndBoundWindow", TestGiftPouchOpen);
        Run("Gift_OptInPressAtMostOnceEvenOnException", () =>
        {
            int presses = 0;
            bool on = true;
            var generation = new GiftItemActions.Generation();
            Action press = () => { Assert(!on, "On cleared before PressKey"); presses++; };
            Assert(!GiftItemActions.Press(generation, () => false, () => on = false, press) && presses == 0, "not ready");
            Assert(GiftItemActions.Press(generation, () => true, () => on = false, press), "ready");
            Assert(!GiftItemActions.Press(generation, () => true, () => on = false, press) && presses == 1, "consumed");
            generation = new GiftItemActions.Generation();
            try { GiftItemActions.Press(generation, () => true, () => on = false, () => { throw new InvalidOperationException(); }); }
            catch (InvalidOperationException) { }
            Assert(!GiftItemActions.Press(generation, () => true, () => on = false, press), "exception consumed");
        });
        Run("Gift_ExactMultisetAndBothLedgerDirections", () =>
        {
            var before = new Dictionary<string, int> { { "old", 4 }, { "a", 2 } };
            var after = new Dictionary<string, int> { { "a", 4 }, { "b", 1 }, { "old", 4 } };
            var expected = new Dictionary<string, int> { { "a", 2 }, { "b", 1 } };
            long credited;
            Assert(GiftItemActions.Exact(before, after, expected, out credited) && credited == 3, "duplicate key");
            after["extra"] = 0;
            Assert(!GiftItemActions.Exact(before, after, expected, out credited), "new unrelated key");
            after.Remove("extra"); after.Remove("old");
            Assert(!GiftItemActions.Exact(before, after, expected, out credited), "removed bystander");
            after["old"] = 4; after.Remove("b");
            Assert(!GiftItemActions.Exact(before, after, expected, out credited) && credited == 2, "partial credit");
            Assert(!GiftItemActions.Exact(before, null, expected, out credited), "missing read");
        });
        Run("Gift_SettlementRequiresClosedConservedReleasedParent", () =>
        {
            for (int mask = 0; mask < 64; mask++)
            {
                bool exact = (mask & 1) != 0, closed = (mask & 2) != 0, conserved = (mask & 4) != 0;
                bool parent = (mask & 8) != 0, exception = (mask & 16) != 0, replaced = (mask & 32) != 0;
                var d = WorldActionExecutor.GiftDecision("modal", 2, exact ? 2 : 1, exact, closed, conserved, parent, exception, replaced, true);
                Assert(d.ok == (mask == 15) && d.giftClaim.windowClosed == closed, "gift combination " + mask);
                Assert(d.retryPolicy == "DO_NOT_RETRY_SAME_INTENT" && d.riskTier == "IRREVERSIBLE", "claim retry");
                Assert(d.evidenceType == (d.ok ? "GIFT_ITEMS_CLAIMED" : "FACTORED_PARTIAL_EFFECT"), "claim evidence");
            }
        });
        Run("Defeat_OnlyMatchedNativeCommitsForAcceptedActions", () =>
        {
            foreach (string cmd in new[] { "end_turn", "play_card", "use_fixed_ability", "use_battle_item" })
            foreach (int end in new[] { 1, 2 })
            {
                var r = new CommandRequest { commandId = "c", commandType = cmd };
                string fp = BridgeProtocol.ComputeRequestFingerprint(r);
                var before = new GameStateSnapshot { sessionId = "s", turn = 3, battleId = "b", sequence = 10 };
                string evidence = cmd == "end_turn" ? "TURN_END_ENTERED_ENEMY_TURN" :
                    cmd == "use_battle_item" ? "BOUND_ITEM_CONSUMED" : "BOUND_SKILL_USED";
                var t = BattleTerminalSettlement.Record(r, before, fp, evidence, end, end, 12, 14);
                Assert(t != null && t.outcome == (end == 1 ? "DEFEAT_GAME_OVER" : "DEFEAT_NO_GAME_OVER"), "matched native path");
                Assert(BattleTerminalSettlement.Record(r, before, fp, evidence, end, 0, 12, 14) == null, "factory without commit");
                Assert(BattleTerminalSettlement.Record(r, before, fp, null, end, end, 12, 14) == null, "no acceptance");
                Assert(BattleTerminalSettlement.Record(r, before, fp, evidence, 3-end, end, 12, 14) == null, "wrong coroutine");
                if (cmd == "use_battle_item")
                    Assert(BattleTerminalSettlement.Record(r, before, fp, "BOUND_SKILL_USED", end, end, 12, 14) == null, "unverified consumption");
                var after = new GameStateSnapshot { sessionId = "s", sequence = 15, battleTerminal = t.Clone() };
                var available = t;
                Assert(BattleTerminalSettlement.Take(ref available, r, before, after) != null, "outside snapshot");
                Assert(BattleTerminalSettlement.Take(ref available, r, before, after) == null, "consumed once");
                after.victoryRewardReady = true;
                Assert(BattleTerminalSettlement.Take(ref t, r, before, after) == null, "victory");
                after.victoryRewardReady = false; after.battleId = "other";
                Assert(BattleTerminalSettlement.Take(ref t, r, before, after) == null, "switched");
                after.battleId = null; after.sessionId = "other";
                Assert(BattleTerminalSettlement.Take(ref t, r, before, after) == null, "session changed");
                after.sessionId = "s"; r.commandId = "later";
                Assert(BattleTerminalSettlement.Take(ref t, r, before, after) == null, "stale latch");
            }
        });
        Run("Settlement_NativeFingerprintVectors", () =>
        {
            var gift = new CommandRequest { commandType = "gift_item_confirm", expectedSequence = 8, expectedStateHash = "ab12",
                payload = new CommandPayload { modalSessionId = "gift-9" } };
            var item = new CommandRequest { commandType = "use_battle_item", expectedBattleId = "battle", expectedStateHash = "ab",
                payload = new CommandPayload { itemSource = "inventory", itemIndex = 3, targetActorId = "ally-1" } };
            Assert(BridgeProtocol.ComputeRequestFingerprint(gift) == "8736375adcce37527a565bf9b333299f5f050cb434f26308a12580ae26bfcea6", "gift fingerprint");
            Assert(BridgeProtocol.ComputeRequestFingerprint(item) == "8dcaca63841212bf0dad4fc62d59555815b602042f23d3215425e980d5864576", "item fingerprint");
        });
        Run("Title_WaitForNativeCameraBeforePublishingOrSettling", () =>
        {
            var loading = new WorldSnapshotDto { sceneMode = "title", unitySceneName = "Main", title = new TitleStateDto { startText = "Continue" } };
            WorldStateReader.PopulateTitleActions(loading, false);
            Assert(!WorldStateReader.TitleReady(loading) && loading.availableWorldActions.Count == 0 &&
                loading.decisionReadiness == "TRANSITIONING", "Native title text can precede the main camera");
            var ready = new WorldSnapshotDto { sceneMode = "title", unitySceneName = "Main", title = loading.title };
            WorldStateReader.PopulateTitleActions(ready, true);
            Assert(WorldStateReader.TitleReady(ready) && ready.availableWorldActions.Count == 2, "Ready title exposes both controls");
            Assert(WorldStateReader.ComputeWorldStateHash(loading) != WorldStateReader.ComputeWorldStateHash(ready), "Bindings change on readiness");
            ready.sceneMode = "keep_playing";
            Assert(!WorldStateReader.TitleReady(ready), "Continue panel still owns the input");
        });
        Run("Resume_RejectPlaceholdersAndDeleteConfirmation", () =>
        {
            foreach (bool deleting in new[] { true, false })
            foreach (string gold in new[] { null, "New Text", "502 G" })
            foreach (string time in new[] { "", "New Text", "00:56:28" })
            {
                var snap = new WorldSnapshotDto { sceneMode = "keep_playing", keepPlaying = new KeepPlayingDto {
                    stageText = "???", timeText = time, goldText = gold, deleteConfirmationOpen = deleting } };
                WorldStateReader.PopulateResumeActions(snap);
                bool ready = !deleting && gold == "502 G" && time == "00:56:28";
                Assert(WorldStateReader.ResumePanelReady(snap.keepPlaying) == ready, "Only use rendered native data");
                Assert(snap.availableWorldActions.Any(a => a.commandType == "keep_playing_continue") == ready, "Resume publication");
                Assert(snap.availableWorldActions.Count == (ready ? 2 : 1) &&
                    snap.availableWorldActions.Last().commandType == "keep_playing_cancel", "A safe exit remains available");
            }
        });
        Run("FormerBareWorldActions_FrameRoutingAndEvidence", TestFormerBareWorldActions);
        Run("WaypointSteering_ProgressAndBoundedRecovery", TestWaypointSteering);
        Run("WaypointSteering_ContactAndSealedCorner", TestContactSteering);
        Run("BattleAudit_WaitPhoenixHide_NativeIL", NativeWaitAndRefusalIL);
        Run("BattleAudit_PaidWaitAndDefeat", PaidWaitAndDefeat);
        Run("BattleAudit_HiddenSelectionRecovery", HiddenSelectionRecovery);
        foreach (string scenario in new[] { "stage", "reward", "early", "foreign", "missing", "phoenix", "phoenixFixed", "phoenixNormal" })
        {
            string test = scenario;
            Run("BattleAudit_WaitOrRefusal_" + test, () => AuditWaitPoll(test));
        }
        Run("FieldWalkWindows_KeepAllInterruptionTypes", TestFieldWalkWindows);
        Run("Reward_ScriptedHandoffRequiresSameContainerAndBattle", TestRewardHandoff);
        Run("Reward_CreditWindowOnlyPublishesOneBoundConfirm", TestCreditConfirmation);
        Run("Reward_CancelDecisionOwnsInput", TestRewardCancelDecision);
        Run("Popup_BackRespectsNativeRestriction", TestPopupBackPolicy);
        Run("Skill_OnlyCompleteListsAllowChoiceOrBack", TestSkillChoiceCompleteness);
        Run("Skill_BoundDrawRemainsAvailable", TestBoundDrawChoice);
        Run("Reward_CancelTransitionRequiresSamePanelAndLoot", TestRewardCancelTransition);
        Run("Reward_NoClaimsBehindOtherWindows", TestObscuredReward);
        Run("CharacterSheet_MinimapFadePreservesOnlyTheSheetBinding", () =>
        {
            var sheet = FrameSnapshot("char_stat");
            sheet.charStat = new CharStatStateDto { selectedCharIndex = 1 };
            sheet.overworld = new OverworldMapDto { stageKey = "Stage3", playerX = 3, playerY = 11 };
            var tile = new VisibleTileDto { x = 8, y = 7, mapIcon = "event", mapIconTint = "#FFFFFFFF" };
            var tiles = sheet.overworld.visibleTiles;
            tiles.Add(tile);
            string hash = WorldStateReader.ComputeWorldStateHash(sheet);
            Assert(WorldStateReader.IsValidStateHash(hash) && ReferenceEquals(sheet.overworld.visibleTiles, tiles) &&
                ReferenceEquals(tiles[0], tile) && tile.mapIcon == "event" && tile.mapIconTint == "#FFFFFFFF",
                "Hashing cannot erase visible art.");
            tile.mapIcon = tile.mapIconTint = null;
            Assert(WorldStateReader.ComputeWorldStateHash(sheet) == hash, "Background fade does not change skill ownership.");
            sheet.charStat.selectedCharIndex = 3;
            Assert(WorldStateReader.ComputeWorldStateHash(sheet) != hash, "Wheel selection changes the owner.");
            sheet.charStat.selectedCharIndex = 1;
            tile.interactableUsed = true;
            Assert(WorldStateReader.ComputeWorldStateHash(sheet) != hash, "Keep changes to the underlying event bound.");
            sheet.sceneMode = "overworld";
            sheet.charStat = null;
            hash = WorldStateReader.ComputeWorldStateHash(sheet);
            tile.mapIcon = "event";
            Assert(WorldStateReader.ComputeWorldStateHash(sheet) != hash, "A new icon is meaningful on the field.");
        });
        Run("Reward_DeliveryAndDiscardFactsUsePublicItemIdentityOnly", () =>
        {
            var row = new WorldItemDto { key = "internal", index = 2, stackCount = 1 };
            var rows = new List<WorldItemDto> { row };
            Assert(WorldActionExecutor.PublicItemLabel(rows, 2, "internal") == "unidentified", "Identification required.");
            row.identified = true;
            Assert(WorldActionExecutor.PublicItemLabel(rows, 1, "internal") == "unidentified", "Other slot.");
            Assert(WorldActionExecutor.PublicItemLabel(rows, 2, "internal") == "internal", "Visible item.");
            var snapshot = new WorldActionExecutor.RewardClaimSnapshot();
            snapshot.expectedNonCurrencyKeyStacks.Add("internal", 2);
            snapshot.BindVisibleRewards(new RewardStateDto { items = rows });
            var facts = new List<string>();
            WorldActionExecutor.AddRewardFact(facts, snapshot, "delivered:", "internal", 2);
            WorldActionExecutor.AddRewardFact(facts, snapshot, "delivered:", "other", 3);
            Assert(facts.SequenceEqual(new[] { "delivered:unidentified" }), "Do not group hidden keys.");
            rows.Add(new WorldItemDto { index = 3, identified = false, stackCount = 1 });
            foreach (bool sameKey in new[] { true, false })
            {
                snapshot.expectedNonCurrencyKeyStacks.Clear();
                snapshot.expectedNonCurrencyKeyStacks["internal"] = sameKey ? 2 : 1;
                if (!sameKey) snapshot.expectedNonCurrencyKeyStacks["unknown"] = 1;
                snapshot.BindVisibleRewards(new RewardStateDto { items = rows });
                facts.Clear();
                foreach (var pair in snapshot.expectedNonCurrencyKeyStacks)
                    WorldActionExecutor.AddRewardFact(facts, snapshot, "remaining:", pair.Key, pair.Value);
                Assert(facts.SequenceEqual(new[] { "remaining:unidentified" }), "Same public rows must produce identical labels.");
            }
        });

        Run("EventInventory_DisplayAndSealedSlotsAreNotTakeable", () =>
        {
            Assert(!FieldItemEventActions.AllowsSingleTake(true, false, false, 1), "Preview.");
            Assert(!FieldItemEventActions.AllowsSingleTake(false, true, false, 1), "Time vault after saving.");
            Assert(!FieldItemEventActions.AllowsSingleTake(false, false, true, 1), "No slot.");
            Assert(!FieldItemEventActions.AllowsSingleTake(false, false, false, 2), "Whole inventory would move.");
            Assert(FieldItemEventActions.AllowsSingleTake(false, false, false, 1), "Single staged item.");
            var world = FrameSnapshot("event");
            world.activeEvent = new ActiveEventDto { canTakeItem = false };
            world.activeEvent.eventInventory.Add(new WorldItemDto { name = "Golden Bread", index = 0 });
            Assert(!WorldStateReader.HasSingleBoundEventItem(world.activeEvent, null), "Missing identity.");
            Assert(!WorldStateReader.HasSingleBoundEventItem(world.activeEvent, "internal"), "Unidentified item.");
            world.activeEvent.eventInventory[0].key = "known";
            Assert(WorldStateReader.HasSingleBoundEventItem(world.activeEvent, "known"), "Identified item.");
            WorldStateReader.PopulateEventActions(world);
            Assert(!world.availableWorldActions.Exists(x => x.commandType == "event_take_item"), "No preview transfer.");
            world.activeEvent.canTakeItem = true;
            WorldStateReader.PopulateEventActions(world);
            Assert(world.availableWorldActions.Count(x => x.commandType == "event_take_item") == 1, "Actual returned item.");
        });

        Run("FieldMana_TracksUpgradeAndVisiblePartyBonusesWithoutWritingBase", () =>
        {
            var run = Blank<TempSaveData>();
            run._AP = 3;
            run.SoulUpgrade.AP = 2;
            Assert(!WorldStateReader.ReadFieldMana(run).HasValue, "Partial load is not a mana reading.");
            run.Passive_Itembase = new List<ItemBase> { null };
            run.FieldBuffs = new List<Buff>();
            Assert(WorldStateReader.ReadFieldMana(run) == 5, "Pre-upgrade amount.");
            run.SoulUpgrade.AP++;
            Assert(WorldStateReader.ReadFieldMana(run) == 6 && run._AP == 3, "The base value stays at three.");
            var relic = Blank<Item_Passive>();
            relic.ItemScript = Blank<PassiveBase>();
            relic.ItemScript.PlusStat = Blank<Stat>();
            relic.ItemScript.PlusStat.MPR = 2;
            run.Passive_Itembase.Add(relic);
            var buff = Blank<Buff>();
            buff.PlusStat = Blank<Stat>();
            buff.PlusStat.MPR = -1;
            run.FieldBuffs.Add(buff);
            run.SpRule = Blank<SpecialRule>();
            run.SpRule.RuleChange = Blank<GameRuleChange>();
            run.SpRule.RuleChange.PlusMana = 1;
            Assert(WorldStateReader.ReadFieldMana(run) == 8, "Relic, field, rule and purchase contribution.");
            var snapshot = FrameSnapshot("char_stat");
            snapshot.economy = new EconomyDto { maxAp = run._AP, effectiveAp = 8 };
            var hash = WorldStateReader.ComputeWorldStateHash(snapshot);
            snapshot.economy.effectiveAp = 7;
            Assert(hash != WorldStateReader.ComputeWorldStateHash(snapshot), "Mana updates invalidate decisions.");
            WorldStateReader.MarkPartyLoading(snapshot);
            Assert(!snapshot.economy.effectiveAp.HasValue, "Do not expose an unrefreshed result.");
        });

        Run("Resume_PartyCacheMustPostdateTheSaveLoad", () =>
        {
            Assert(!WorldActionExecutor.FreshPartyStat(90, 89, 23), "Base stats precede the loaded equipment.");
            Assert(!WorldActionExecutor.FreshPartyStat(90, 90, 23), "PartyAdd is not a post-load refresh.");
            Assert(!WorldActionExecutor.FreshPartyStat(90, 270, 0), "No populated cache.");
            Assert(WorldActionExecutor.FreshPartyStat(90, 270, 23), "A refresh can yield the very same stats.");
            var field = FrameSnapshot("overworld");
            field.unitySceneName = "Field";
            field.overworld = new OverworldMapDto { stageKey = "Stage3", mapReady = true, playerX = 3, playerY = 11,
                gates = new Dictionary<string, bool> { { "camera_settled", false } } };
            field.party.Add(new PartyMemberDto { maxHp = 23 });
            field.availableWorldActions.Add(new WorldActionDto { commandType = "open_char_stat" });
            Assert(!WorldActionExecutor.ResumedExpeditionReady(field, "Stage3"), "Camera is still transitioning.");
            field.overworld.gates["camera_settled"] = true;
            Assert(WorldActionExecutor.ResumedExpeditionReady(field, "Stage3"), "Normal field can settle.");
            Assert(!WorldActionExecutor.ResumedExpeditionReady(field, "Stage1_1"), "A different restored map is not evidence.");
            WorldStateReader.MarkPartyLoading(field);
            Assert(!WorldActionExecutor.ResumedExpeditionReady(field, "Stage3") && field.party.Count == 0 &&
                field.availableWorldActions.Count == 0 && field.decisionReadiness == "TRANSITIONING",
                "Never publish transient base stats as the restored build.");
            field.sceneMode = "char_stat";
            field.charStat = new CharStatStateDto();
            field.party.Add(new PartyMemberDto { maxHp = 23 });
            field.availableWorldActions.Add(new WorldActionDto { commandType = "char_stat_level_up" });
            field.decisionReadiness = "READY";
            WorldStateReader.MarkPartyLoading(field);
            Assert(field.party.Count == 0 && field.charStat == null && field.availableWorldActions.Count == 0 &&
                field.unreadableDecisionReason == WorldStateReader.PartyRefreshPending, "Opening a sheet cannot bypass refresh.");
        });

        Run("World_RequestBudgetHonorsExtendedResumeDefault", () =>
        {
            Assert(WorldActionExecutor.WorldTimeout(null, 25000) == 25000 &&
                WorldActionExecutor.WorldTimeout(25000, 25000) == 25000, "Explicit resume budget must match the default.");
            Assert(WorldActionExecutor.WorldTimeout(300, 25000) == 300 &&
                WorldActionExecutor.WorldTimeout(50000, 4000) == 15000, "Short requests and ordinary caps remain enforced.");
        });
        Run("Ledger_ExactRunIdentityCountsAndStatus", TestSettlementLedger);
        Run("Binding_SaveManagerSlotDataAndRunMustAllMatch", TestSaveBinding);
        Run("Overworld_MapReadinessRequiresPopulatedMapAndLivePlayer", TestOverworldMapReadiness);
        Run("Defeat_InstrumentOnlyNativeCommitCalls", TestCommitMarkers);
        Run("Settlement_DeepCloneHistory", () =>
        {
            var v = new CommandVerificationDto { giftClaim = new GiftClaimDto { expectedCount = 1 },
                handoff = new WorldHandoffDto { stableFrames = 2 }, battleTerminal = new BattleTerminalDto { sourceTurn = 3 } };
            var c = v.Clone();
            c.giftClaim.expectedCount++; c.handoff.stableFrames++; c.battleTerminal.sourceTurn++;
            Assert(v.giftClaim.expectedCount == 1 && v.handoff.stableFrames == 2 && v.battleTerminal.sourceTurn == 3, "independent evidence");
        });
    }

    private static void TestStartedLoadPoll()
    {
        var dispatcher = new MainThreadDispatcher();
        int evaluations = 0;
        using (var stop = new ManualResetEventSlim(false))
        {
            var mainThread = new Thread(() =>
            {
                while (!stop.IsSet)
                {
                    dispatcher.Drain();
                    Thread.Sleep(1);
                }
            });
            mainThread.Start();
            try
            {
                var result = dispatcher.InvokeCancellable(() =>
                {
                    evaluations++;
                    Thread.Sleep(250);
                    return "settled";
                }, 150, CancellationToken.None, null, completionTimeoutMs: 1000);
                Assert(result.Kind == DispatchResultKind.Completed && result.Value == "settled" &&
                    evaluations == 1, "use the started callback's result without issuing a new poll");
            }
            finally
            {
                stop.Set();
                mainThread.Join();
            }
        }
    }

    private static void TestGiftNativeRows()
    {
        using (var assembly = Mono.Cecil.AssemblyDefinition.ReadAssembly(typeof(GiftItemWindow).Assembly.Location))
        {
            var window = assembly.MainModule.GetType("GiftItemWindow");
            foreach (string method in new[] { "Co_Init", "Co_InitList" })
            {
                var coroutine = window.NestedTypes.Single(t => t.Name.StartsWith("<" + method + ">"));
                var step = coroutine.Methods.Single(m => m.Name == "MoveNext").Body.Instructions;
                int instantiate = step.ToList().FindIndex(i => i.Operand is Mono.Cecil.MethodReference &&
                    ((Mono.Cecil.MethodReference)i.Operand).Name == "Instantiate");
                Assert(instantiate >= 3 &&
                    ((Mono.Cecil.FieldReference)step[instantiate - 3].Operand).Name == "GiftItemEntryPrefab" &&
                    ((Mono.Cecil.FieldReference)step[instantiate - 1].Operand).Name == "ItemContainer", method + " direct child");
                var calls = step.Select(i => i.Operand as Mono.Cecil.MethodReference).Where(m => m != null).ToList();
                Assert(calls.Any(m => m.FullName.Contains("GetComponent<GiftItemEntry>")) &&
                    calls.Any(m => m.DeclaringType.Name == "GiftItemEntry" && m.Name == "Init"), method + " real row");
                Assert(calls.Any(m => m.Name == "MoveNext") == (method == "Co_InitList"), method + " only list iterates");
            }
            foreach (var initializer in window.Methods.Where(m => m.Name == "InitList" ||
                (m.Name == "Init" && m.Parameters[0].ParameterType.Name == "GDEItem_FriendshipData")))
            {
                string source = initializer.Name == "InitList" ? "DataList" : "Data";
                Assert(initializer.Body.Instructions.Any(i => i.OpCode == Mono.Cecil.Cil.OpCodes.Stfld &&
                    ((Mono.Cecil.FieldReference)i.Operand).Name == source), source + " binds window");
            }
        }
        var single = GiftItemActions.DescribeEntry(0, null, 1);
        Assert(single.displayName == null && single.icon == 1,
            "single entry still exists when only the icon is rendered");
        var listRow = GiftItemActions.DescribeEntry(1, "Displayed gift", 2);
        Assert(listRow.index == 1 && listRow.displayName == "Displayed gift" && listRow.icon == 2,
            "list entry exposes rendered text and icon");
        Assert(GiftItemActions.DescribeEntry(0, null, null) == null, "fully hidden row cannot be published");
    }

    private static void TestGiftPouchOpen()
    {
        var pouch = Blank<Item_Consume>();
        var otherPouch = Blank<Item_Consume>();
        var inventory = new List<ItemBase> { pouch, otherPouch };
        Assert(!WorldActionExecutor.MapInventoryItemConsumed(inventory, 0, pouch, 1), "pouch still present");
        inventory[0] = null;
        Assert(WorldActionExecutor.MapInventoryItemConsumed(inventory, 0, pouch, 1) &&
            ReferenceEquals(inventory[1], otherPouch), "consumed exactly the selected pouch");
        for (int mask = 0; mask < 4; mask++)
        {
            bool consumed = (mask & 1) != 0, bound = (mask & 2) != 0;
            var tick = WorldActionExecutor.EvaluateGiftPouchOpen(consumed, bound, false, null);
            var final = WorldActionExecutor.EvaluateGiftPouchOpen(consumed, bound, true, null);
            Assert(tick.done == (mask == 3) && final.ok == (mask == 3), "both proofs are required");
            Assert(final.retryPolicy == "DO_NOT_RETRY_SAME_INTENT", "consumption cannot be replayed");
            Assert(mask == 3 ? final.status == CommandStatus.Succeeded && final.evidenceType == "GIFT_WINDOW_OPENED"
                && final.modalType == "GiftItemWindow" : final.status == CommandStatus.OutcomeUnknown,
                "opening settles even while the native confirmation animation is running");
        }
    }

    private static void TestSettleDispatch(bool persistentPause, bool evaluatorThrows)
    {
        var dispatcher = new MainThreadDispatcher();
        var route = MakePreRunFake();
        bool triggered = false;
        int capturesAfterTrigger = 0;
        route.OnPreRunToggle = entry =>
        {
            ((FakeRoutePrimitives.FakePreRunChar)entry.nativeButton).Selected = true;
            triggered = true;
        };
        int budget = persistentPause ? 300 : 5000;
        var executor = new WorldActionExecutor(dispatcher, () =>
        {
            if (triggered)
            {
                capturesAfterTrigger++;
                if (evaluatorThrows) throw new OperationCanceledException("Injected capture failure.");
            }
            return route.CaptureSnapshot();
        }, null, routePrimitives: route, settlePollMs: 20, settleMaxWaitMs: budget);

        using (var done = new ManualResetEventSlim(false))
        {
            var mainThread = new Thread(() =>
            {
                while (!done.IsSet && !triggered)
                {
                    dispatcher.Drain();
                    Thread.Sleep(1);
                }
                if (persistentPause) done.Wait();
                else if (!evaluatorThrows) done.Wait(1700);
                while (!done.IsSet)
                {
                    dispatcher.Drain();
                    Thread.Sleep(1);
                }
                dispatcher.Drain(); // A cancelled poll must not run even when the queue drains again.
            });
            mainThread.Start();
            CommandResultDto result;
            int http;
            try
            {
                result = RunWorldCmd(executor, "pre_run_toggle_char",
                    new CommandPayload { charIndex = 0, characterKey = "Hein" }, out http, timeoutMs: budget);
            }
            finally
            {
                done.Set();
                mainThread.Join();
            }
            Assert(triggered, "the native action must run before the pause");
            if (persistentPause)
                Assert(http == 504 && result.status == CommandStatus.OutcomeUnknown && result.errorCode == "OUTCOME_UNKNOWN"
                    && !result.ok && capturesAfterTrigger == 0, "settle deadline expires without a snapshot");
            else if (evaluatorThrows)
                Assert(http == 500 && result.status == CommandStatus.OutcomeUnknown && result.errorCode == "SETTLE_POLL_EXCEPTION"
                    && capturesAfterTrigger == 1, "an evaluator exception is not a queued cancellation");
            else
                Assert(http == 200 && result.status == CommandStatus.Succeeded && result.ok && capturesAfterTrigger == 1
                    && result.verification.evidenceType == "PRE_RUN_CHAR_TOGGLED", "fresh evidence after a cancelled dispatch settles");
        }
    }

    private static void TestSettlementHistoryFailure(string command, params string[] evidenceTypes)
    {
        var finalize = typeof(CommandExecutor).GetMethod("FinalizeAndStore", BindingFlags.Instance | BindingFlags.NonPublic);
        foreach (string evidence in evidenceTypes)
        {
            var history = new CommandHistoryStore(null);
            history.CloneOverride = dto =>
            {
                if (dto.verification != null) throw new InvalidOperationException("settlement receipt clone failed");
                return dto.Clone();
            };
            var executor = new CommandExecutor(new MainThreadDispatcher(), null, null, null, history,
                (ms, frames) => null, null, null, 1000, 15);
            var request = new CommandRequest { protocolVersion = BridgeProtocol.ProtocolVersion,
                commandId = evidence, commandType = command };
            string fingerprint = BridgeProtocol.ComputeRequestFingerprint(request);
            var input = new CommandResultDto { commandId = evidence, commandType = command, requestFingerprint = fingerprint,
                status = CommandStatus.Succeeded, ok = true, executionStage = ExecutionStage.Completed,
                verification = new CommandVerificationDto { evidenceType = evidence } };
            if (command == "wait_turn")
            {
                input.snapshot = evidence == "PROGRAM_MASTER_BATTLE_VICTORY"
                    ? MakeSnap(104, "handoff", false, "BATTLE_ENDED", new List<int>(),
                        battleId: "pm", status: "ended", inBattle: false, battleEnded: true)
                    : MakeSnap(104, "wait", true, "READY", new List<int>());
            }
            else if (command != "example") input.worldSnapshot = FrameSnapshot("overworld");
            var output = (CommandResultDto)finalize.Invoke(executor, new object[] { input });
            CommandResultDto stored;
            ErrorResponseDto error;
            int status;
            Assert(executor.TryGetCommandResult(input.commandId, out stored, out status, out error) && status == 200, "fallback in history");
            var replay = executor.Execute(request, CancellationToken.None, out status);
            Assert(replay.duplicate, "fallback must prevent replay");
            foreach (var receipt in new[] { output, stored, replay })
                Assert(!receipt.ok && receipt.status == CommandStatus.OutcomeUnknown &&
                    receipt.errorCode == "SETTLEMENT_HISTORY_UNAVAILABLE" && receipt.requestFingerprint == fingerprint &&
                    receipt.executionStage == ExecutionStage.SideEffectPossible && !receipt.retryable &&
                    !receipt.retryRequiresNewCommandId && receipt.snapshot == null &&
                    receipt.worldSnapshot == null && receipt.verification == null,
                    command + " " + evidence);
        }
    }
}
