using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using ChronoArkGameBridge;

public static partial class CommandExecutorDynamicTests
{
    private static void RunDrawTests()
    {
        Run("S2_DrawTwoStageIdentityHistoryAndInterlock", TestDrawIdentity);
        Run("S2_DrawPurchaseRejectionsAndPartial", TestDrawPurchaseFaults);
        Run("S2_DrawSelectionFaultsAndExternalChanges", TestDrawSelectionFaults);
        Run("S2_DrawTimeoutAndRestartProtection", TestDrawTimeoutRestart);
        Run("S2_DrawLearningWaitsForOriginalChooserClosure", TestDrawDelayedClosure);
        Run("S2_DrawLearningSettleRefusesReplacementAndTimeout", TestDrawSettleFaults);
    }

    private sealed class DrawFake : WorldActionExecutor.INativeDrawPrimitives
    {
        internal readonly object Page = new object();
        internal object Run = new object();
        internal int Souls = 5;
        internal int Count;
        internal int Purchases;
        internal int Clicks;
        internal bool BuyEnabled = true;
        internal int? Quote = 2;
        internal Action<DrawFake> OnPurchase;
        internal Action<DrawFake, WorldActionExecutor.DrawCandidate> OnSelect;
        internal WorldActionExecutor.DrawModal Modal;
        internal int ModalReadsUntilClose;
        internal readonly List<string> Skills = new List<string> { "Lucy_base" };

        public WorldActionExecutor.DrawNativeState ReadState()
        {
            return new WorldActionExecutor.DrawNativeState
            {
                run = Run, quote = Quote,
                values = new DrawStateDto
                {
                    soulstones = Souls, purchaseCount = Count, lucySkills = new List<string>(Skills)
                }
            };
        }

        public object ReadPurchasePage() { return BuyEnabled ? Page : null; }
        public WorldActionExecutor.DrawModal ReadModal()
        {
            if (ModalReadsUntilClose > 0 && --ModalReadsUntilClose == 0) Modal = null;
            return Modal;
        }

        public void Purchase(object page)
        {
            Assert(ReferenceEquals(Page, page), "wrong page");
            Purchases++;
            if (OnPurchase != null) { OnPurchase(this); return; }
            NormalPurchase();
        }

        internal void NormalPurchase()
        {
            Souls -= Quote.Value;
            Count++;
            Modal = new WorldActionExecutor.DrawModal { handle = new object(), mandatory = true, hasDrawDelegate = true };
            for (int i = 0; i < 3; i++)
                Modal.candidates.Add(new WorldActionExecutor.DrawCandidate
                {
                    skill = new object(), button = new object(), ownerPage = Page, canClick = true,
                    guid = Guid.NewGuid().ToString("D"), key = "Lucy_skill_" + i, name = "Identical label"
                });
        }

        public void Select(object button)
        {
            Clicks++;
            var selected = Modal.candidates.Find(c => ReferenceEquals(c.button, button));
            Assert(selected != null, "selected button was not found");
            if (OnSelect != null) { OnSelect(this, selected); return; }
            Skills.Add(selected.key);
            Modal = null;
        }
    }

    private sealed class DrawFixture : IDisposable
    {
        private readonly MainThreadDispatcher dispatcher = new MainThreadDispatcher();
        private readonly ManualResetEventSlim stop = new ManualResetEventSlim(false);
        private readonly Thread worker;
        private readonly string directory;
        private long sequence;
        private int worldVersion;
        internal readonly DrawFake Native = new DrawFake();
        internal readonly string Session = Guid.NewGuid().ToString("N");
        internal WorldActionExecutor World;
        internal CommandExecutor Executor;
        internal int Http;

        internal DrawFixture()
        {
            directory = Path.Combine(Path.GetTempPath(), "ChronoArkDrawTests-" + Guid.NewGuid().ToString("N"));
            Restart();
            worker = new Thread(() =>
            {
                while (!stop.IsSet) { dispatcher.Drain(); Thread.Sleep(2); }
            });
            worker.Start();
        }

        internal void Restart()
        {
            World = new WorldActionExecutor(dispatcher, Snapshot, null, drawPrimitives: Native,
                drawJournal: new DrawJournal(directory), settlePollMs: 10, settleMaxWaitMs: 160);
            var registry = new BattleEntityRegistry();
            Executor = new CommandExecutor(dispatcher, registry, null, null, new CommandHistoryStore(null, 6),
                null, null, worldExecutor: World);
        }

        private WorldSnapshotDto Snapshot()
        {
            return new WorldSnapshotDto
            {
                sequence = ++sequence, sessionId = Session,
                sceneMode = Native.Modal == null ? "char_stat" : "select_skill",
                stateHash = Native.Modal == null ? "draw-purchase-state" : "drifting-" + ++worldVersion,
                writeProtection = World.GetWriteProtectionState()
            };
        }

        internal CommandResultDto Send(CommandRequest command)
        {
            return Executor.Execute(command, CancellationToken.None, out Http);
        }

        internal CommandResultDto Buy(string id = "buy", int timeout = 4000)
        {
            return Send(new CommandRequest
            {
                protocolVersion = 1, commandId = id, commandType = "char_stat_upgrade_draw",
                expectedStateHash = "draw-purchase-state", timeoutMs = timeout
            });
        }

        internal static CommandRequest Choice(DrawEvidenceDto receipt, int slot, string id = "select")
        {
            return new CommandRequest
            {
                protocolVersion = 1, commandId = id, commandType = "world_select_skill",
                payload = new CommandPayload
                {
                    drawOperationId = receipt.operationId, drawCandidateSetId = receipt.candidateSetId,
                    drawVersion = receipt.drawVersion, drawCandidateId = receipt.candidates[slot].candidateId
                }
            };
        }

        public void Dispose()
        {
            stop.Set();
            worker.Join(5000);
            stop.Dispose();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static void TestDrawIdentity()
    {
        using (var f = new DrawFixture())
        {
            var paid = f.Buy();
            var receipt = paid.verification.draw;
            Assert(f.Http == 200 && paid.status == CommandStatus.SucceededAwaitingModalChoice
                && receipt.stage == "SELECTION_PENDING" && receipt.after.soulstones == 3
                && receipt.after.lucySkills.Count == 1 && f.World.IsDrawWriteBlocked, "purchase must stop at choice");

            var duplicate = f.Buy();
            Assert(duplicate.duplicate && f.Native.Purchases == 1 && duplicate.verification.draw.operationId == receipt.operationId,
                "lost purchase receipt must replay without charging");
            Assert(f.Buy("other").errorCode != null && f.Native.Purchases == 1, "second purchase blocked");
            Assert(f.Send(new CommandRequest { protocolVersion = 1, commandType = "play_card", commandId = "fight" })
                .errorCode == "DRAW_WRITE_BLOCKED", "battle writes blocked by same lease");

            var legacy = new CommandRequest { protocolVersion = 1, commandType = "world_select_skill",
                commandId = "legacy", payload = new CommandPayload { optionIndex = 0 } };
            Assert(f.Send(legacy).errorCode == "DRAW_WRITE_BLOCKED", "legacy index cannot choose Draw");
            var invalid = DrawFixture.Choice(receipt, 1, "invalid");
            invalid.payload.drawCandidateSetId = "old-set";
            Assert(f.Send(invalid).errorCode == "DRAW_BINDING_MISMATCH" && f.Native.Clicks == 0, "stale set refused");
            var misdirected = DrawFixture.Choice(receipt, 1, "wrong-target");
            misdirected.payload.characterKey = "Priest";
            Assert(f.Send(misdirected).errorCode == "DRAW_BINDING_MISMATCH" && f.Native.Clicks == 0, "wrong target refused");

            // Reverse visible order and change the world hash on every observation.
            f.Native.Modal.candidates.Reverse();
            var selection = DrawFixture.Choice(receipt, 1);
            var done = f.Send(selection);
            Assert(f.Http == 200 && done.status == CommandStatus.Succeeded && !f.World.IsDrawWriteBlocked
                && done.verification.draw.nativeSkillKey == "Lucy_skill_1"
                && f.Native.Skills.Contains("Lucy_skill_1") && f.Native.Clicks == 1, "bound native choice must complete");
            string parityPath = Environment.GetEnvironmentVariable("CHRONOARK_DRAW_PARITY_EXPORT_PATH") ??
                Environment.GetEnvironmentVariable("CHRONOARK_DRAW_PARITY_PATH");
            if (!string.IsNullOrEmpty(parityPath))
                File.WriteAllText(parityPath, StateSerializer.SerializeObject(new[] { paid, done }, indented: true));
            Assert(f.Send(selection).duplicate && f.Native.Clicks == 1, "lost selection receipt must replay");
            var changed = DrawFixture.Choice(receipt, 2);
            Assert(f.Send(changed).errorCode == "IDEMPOTENCY_KEY_CONFLICT" && f.Native.Clicks == 1,
                "candidate identity must be in the request fingerprint");

            f.Restart();
            Assert(f.Buy().errorCode == "DRAW_REQUEST_ALREADY_RECORDED" && f.Native.Purchases == 1,
                "finished purchase ID must not be replayed after restart");
            var next = f.Buy("brand-new");
            Assert(next.status == CommandStatus.SucceededAwaitingModalChoice, "new purchase permitted after completion");
            Assert(f.Send(DrawFixture.Choice(receipt, 1, "stale")).errorCode == "DRAW_BINDING_MISMATCH",
                "old candidate cannot select in subsequent purchase");
        }
    }

    private static void TestDrawPurchaseFaults()
    {
        foreach (Action<DrawFake> setup in new Action<DrawFake>[] {
            n => n.Souls = 1, n => n.BuyEnabled = false, n => n.Quote = null, n => n.Count = 8 })
        {
            using (var f = new DrawFixture())
            {
                setup(f.Native);
                Assert(f.Buy().errorCode == "DRAW_PURCHASE_INELIGIBLE" && f.Native.Purchases == 0,
                    "bad eligibility must produce zero native calls");
            }
        }

        foreach (Action<DrawFake> change in new Action<DrawFake>[] {
            n => { n.Souls--; throw new InvalidOperationException(); },
            n => { n.NormalPurchase(); n.Modal.candidates.Clear(); },
            n => { n.NormalPurchase(); n.Modal.candidates[0].key = n.Modal.candidates[0].guid; },
            n => { n.NormalPurchase(); n.Modal.candidates[1].guid = n.Modal.candidates[0].guid; },
            n => { n.NormalPurchase(); n.Modal.candidates[0].ownerPage = new object(); },
            n => { n.NormalPurchase(); n.Skills.Add("unexpected"); } })
        {
            using (var f = new DrawFixture())
            {
                f.Native.OnPurchase = change;
                Assert(f.Buy().errorCode == "DRAW_PARTIAL" && f.World.IsDrawWriteBlocked && f.Native.Purchases == 1,
                    "purchase side effect without exact attributable selection must lock");
            }
        }

        using (var f = new DrawFixture())
        {
            f.Native.OnPurchase = n => { n.NormalPurchase(); n.Run = new object(); };
            Assert(f.Buy().errorCode == "DRAW_UNVERIFIED" && f.World.IsDrawWriteBlocked, "run switch is not evidence");
        }
    }

    private static void TestDrawSelectionFaults()
    {
        foreach (Action<DrawFake> mutate in new Action<DrawFake>[] {
            n => n.Modal.handle = new object(), n => n.Modal.candidates[1].button = new object(),
            n => n.Modal.candidates[1].key = "changed", n => n.Run = new object(),
            n => n.Skills.Add("outside-write"), n => n.Modal = null })
        {
            using (var f = new DrawFixture())
            {
                var receipt = f.Buy().verification.draw;
                mutate(f.Native);
                Assert(f.Send(DrawFixture.Choice(receipt, 1)).errorCode == "DRAW_UNVERIFIED"
                    && f.Native.Clicks == 0 && f.World.IsDrawWriteBlocked, "invalidated attribution must block without click");
            }
        }

        using (var f = new DrawFixture())
        {
            var receipt = f.Buy().verification.draw;
            f.Native.Modal.candidates[1].canClick = false;
            Assert(f.Send(DrawFixture.Choice(receipt, 1, "not-clickable")).errorCode == "DRAW_CANDIDATE_UNAVAILABLE"
                && f.Native.Clicks == 0, "pre-click refusal is safely retryable with new command");
            f.Native.Modal.candidates[1].canClick = true;
            Assert(f.Send(DrawFixture.Choice(receipt, 1)).ok && f.Native.Clicks == 1, "later native-ready button works");
        }

        foreach (bool wrongSkill in new[] { false, true })
        {
            using (var f = new DrawFixture())
            {
                f.Native.Skills.Add("Lucy_skill_1"); // Pre-existing copy must never prove this action.
                var receipt = f.Buy().verification.draw;
                f.Native.OnSelect = (n, c) => { if (wrongSkill) n.Skills.Add("wrong"); n.Modal = null; };
                var result = f.Send(DrawFixture.Choice(receipt, 1));
                Assert(result.errorCode == (wrongSkill ? "DRAW_PARTIAL" : "DRAW_UNVERIFIED")
                    && f.World.IsDrawWriteBlocked && f.Native.Clicks == 1, "closing modal alone cannot complete learning");
            }
        }
    }

    private static void TestDrawDelayedClosure()
    {
        using (var f = new DrawFixture())
        {
            var receipt = f.Buy().verification.draw;
            f.Native.OnSelect = (n, c) =>
            {
                n.Skills.Add(c.key);
                n.ModalReadsUntilClose = 3;
            };
            var command = DrawFixture.Choice(receipt, 1);
            var completed = f.Send(command);
            Assert(f.Http == 200 && completed.verification.draw.stage == "COMPLETED"
                && completed.verification.draw.after.lucySkills.Contains("Lucy_skill_1")
                && completed.verification.afterSequence > completed.verification.draw.evidenceSequence
                && !completed.worldSnapshot.writeProtection.drawWriteBlocked && f.Native.Clicks == 1,
                "verified skill must wait for original chooser closure and release protection without another click");
            Assert(f.Send(command).duplicate && f.Native.Clicks == 1, "complete history must replay");
        }
    }

    private static void TestDrawSettleFaults()
    {
        foreach (bool replaced in new[] { false, true })
        {
            using (var f = new DrawFixture())
            {
                var receipt = f.Buy().verification.draw;
                f.Native.OnSelect = (n, c) =>
                {
                    n.Skills.Add(c.key);
                    if (replaced) n.Modal.handle = new object();
                };
                var result = f.Send(DrawFixture.Choice(receipt, 1));
                Assert(result.errorCode == "DRAW_UNVERIFIED" && result.verification.draw.reason ==
                    (replaced ? "LEARNING_MODAL_REPLACED" : "LEARNING_MODAL_STILL_OPEN")
                    && result.verification.draw.after.lucySkills.Contains("Lucy_skill_1")
                    && result.verification.riskTier == "IRREVERSIBLE"
                    && result.verification.provenFacts != null && result.verification.provenFacts.Contains("skill_written:Lucy_skill_1")
                    && result.verification.openQuestions != null && result.verification.openQuestions.Contains(replaced ? "LEARNING_MODAL_REPLACED" : "LEARNING_MODAL_STILL_OPEN")
                    && result.verification.retryPolicy == "DO_NOT_RETRY_SAME_INTENT"
                    && f.Native.Clicks == 1 && f.World.IsDrawWriteBlocked,
                    "verified skill with unresolved or replaced chooser must retain factored facts and block retry");
            }
        }
    }

    private static void TestDrawTimeoutRestart()
    {
        using (var f = new DrawFixture())
        using (var unblock = new ManualResetEventSlim(false))
        {
            f.Native.OnPurchase = n => { n.NormalPurchase(); unblock.Wait(3000); };
            try
            {
                var timed = f.Buy(timeout: 300);
                Assert(f.Http == 504 && timed.status == CommandStatus.OutcomeUnknown && f.Executor.IsActionInFlight,
                    "running timeout must retain lease");
                var conflict = f.Buy("timeout-conflict");
                Assert(conflict.errorCode == "ACTION_IN_FLIGHT" && f.Native.Purchases == 1, "late purchase cannot race");
            }
            finally { unblock.Set(); }

            Assert(SpinWait.SpinUntil(() => !f.Executor.IsActionInFlight, 3500), "late callback releases lease");
            Assert(f.World.IsDrawWriteBlocked && f.Buy("late-conflict").errorCode != null, "paid operation blocks new writes");
            f.Restart();
            Assert(f.World.IsDrawWriteBlocked && f.Buy("restart-buy").errorCode != null
                && f.Native.Purchases == 1, "unfinished journal blocks practice after restart");
        }
    }
}
