using System;
using System.Reflection;
using System.Threading;
using ChronoArkGameBridge;
using World = ChronoArkGameBridge.WorldActionExecutor;

public static partial class CommandExecutorDynamicTests
{
    private static class WorldWalkAndEquipPurityTests
    {
        internal static void RunAll(Action<string, Action> run)
        {
            run("W07_StoreEncounterFirstBattleFrame", () => Interrupt("battle"));
            run("W07_StoreCharacterMenu", () => Interrupt("char_stat"));
            run("W07_StoreFullMap", () => Interrupt("overworld"));
            run("W07_StoreRequiresDispatchAndBoundShelf", Store);
            run("W07_RejectUnprovenBattle", RejectBattle);
            run("W07_FacilityEncounter", Facility);
            run("P106_CompensationWatchReadPurity", ReadPurity);
        }

        private static World.WorldTriggerResult Walk(WorldSnapshotDto before, World.LocomotionJob job,
            Func<object> shelf, Func<object> active, object previous = null, bool sameRun = true)
        {
            var result = World.WorldTriggerResult.WithLocomotion(before, job);
            World.BindStoreOpening(result, shelf, () => job.Detail);
            World.BindPathInterruption(result, job, true, 3, 4, () => active() == null,
                () => sameRun, previous, active);
            return result;
        }

        private static void Interrupt(string scene)
        {
            var job = new World.LocomotionJob(4000);
            object battle = null;
            int probes = 0;
            using (var h = new WorldFrameHarness("overworld_interact_tile", before =>
                Walk(before, job, () => { probes++; return null; }, () => battle)))
            {
                h.Snapshot.runMeta = new RunMetaDto { stageKey = "Stage1_1" };
                h.Tick(1, 10);
                job.PathStopReason = World.InteractionStopReason(false, true, scene == "battle", true);
                job.PathDistance = 1;
                job.Complete(true, true, job.PathStopReason);
                h.Snapshot = FrameSnapshot("field_loading");
                h.Snapshot.sequence = 1;
                h.Tick(2, 20);
                Assert(h.Result == null, "loading is not proof");
                if (scene == "battle") battle = new object();
                h.Snapshot = FrameSnapshot(scene);
                h.Snapshot.overworld.fullMapOpen = scene == "overworld";
                h.Snapshot.runMeta = new RunMetaDto { stageKey = "Stage1_1" };
                h.Snapshot.sequence = 2;
                h.Tick(3, 30);
                var receipt = h.WaitForReceipt();
                Assert(probes == 0, "no store probe before dispatch");
                Assert(scene == "battle"
                    ? h.HttpStatus == 200 && receipt.ok && receipt.verification.evidenceType == "LOCOMOTION_ENCOUNTER_TRIGGERED"
                    : h.HttpStatus == 409 && receipt.errorCode == "LOCOMOTION_INTERRUPTED" &&
                        receipt.verification.evidenceType == "LOCOMOTION_MODAL_OPENED", "wrong interruption receipt");
            }
        }

        private static void Store()
        {
            var job = new World.LocomotionJob(4000) { PathStopReason = "MODAL_OPENED" };
            object window = new object();
            var result = Walk(FrameSnapshot("overworld"), job, () => window, () => null);
            var store = FrameSnapshot("store");
            store.sequence = 1;
            store.storeDetail = new StoreStateDto { subMode = "buy" };
            Assert(!result.customSettleEvaluator(store, true).ok, "uninvoked store");
            job.TriggeredEvent = Blank<EventObject>();
            job.PathStopReason = "INTERACTED_store";
            window = null;
            Assert(!result.customSettleEvaluator(store, false).done, "unbound shelf");
            window = new object();
            Assert(result.frameSignal() == window && result.customSettleEvaluator(store, false).evidenceType ==
                "STORE_BUY_OPENED", "bound shelf");
        }

        private static void Facility()
        {
            var job = new World.LocomotionJob(4000) { PathStopReason = "ENCOUNTER_TRIGGERED", CampFacilityApproach = true };
            var before = FrameSnapshot("overworld");
            var latest = FrameSnapshot("battle");
            before.runMeta = latest.runMeta = new RunMetaDto { stageKey = "Stage1_Camp" };
            latest.sequence = 1;
            var result = World.WorldTriggerResult.WithLocomotion(before, job);
            result.frameSignal = () => { throw new Exception("facility signal"); };
            result.customSettleEvaluator = (_, deadline) => { throw new Exception("facility probe"); };
            World.BindPathInterruption(result, job, false, 3, 4, () => false, () => true, null, () => new object());
            Assert(result.frameSignal() != null && result.customSettleEvaluator(latest, false).evidenceType ==
                "LOCOMOTION_ENCOUNTER_TRIGGERED", "facility probe bypassed");
        }

        private static void RejectBattle()
        {
            foreach (string fault in new[] { "absent", "old", "run", "session", "stale", "hash", "ending", "stage" })
            {
                var job = new World.LocomotionJob(4000) { PathStopReason = "ENCOUNTER_TRIGGERED" };
                var old = new object();
                var before = FrameSnapshot("overworld");
                before.runMeta = new RunMetaDto { stageKey = "Stage1_1" };
                var result = Walk(before, job, () => new object(),
                    () => fault == "absent" ? null : fault == "old" ? old : new object(), old, fault != "run");
                var latest = FrameSnapshot(fault == "ending" ? "battle_ending" : "battle");
                latest.runMeta = new RunMetaDto { stageKey = fault == "stage" ? "Stage1_2" : "Stage1_1" };
                if (fault != "stale") latest.sequence = 1;
                if (fault == "session") latest.sessionId = "other";
                if (fault == "hash") latest.stateHash = "hash_err";
                Assert(!result.customSettleEvaluator(latest, false).done &&
                    result.customSettleEvaluator(latest, true).status == CommandStatus.OutcomeUnknown, fault);
            }
        }

        private static void ReadPurity()
        {
            var rt = new FakeEquipContainerPrimitives { ThrowInventoryPutAfterWrite = true,
                AsyncListenerCompleteOnFrame = 2, AsyncListenerAtkDelta = 7 };
            rt.Inventory.Add(new FakeEquipContainerPrimitives.FakeItem
                { Key = "Ilya_Sword_0", IsEquip = true, HasIpEquipListener = true });
            var ch = new FakeEquipContainerPrimitives.FakePartyChar { BaseAtk = 10 };
            ch.Equip[0] = new FakeEquipContainerPrimitives.FakeItem { Key = "Old_Sword", IsEquip = true };
            rt.Party.Add(ch);
            var disp = new MainThreadDispatcher();
            var exec = new World(disp, rt.CaptureSnapshot, null, equipPrimitives: rt);
            using (var stop = new ManualResetEventSlim(false))
            {
                var thread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(5); } });
                thread.Start();
                try
                {
                    int code;
                    var res = RunWorldCmd(exec, "equip_inventory_item",
                        new CommandPayload { itemIndex = 0, charIndex = 0, equipSlot = 0 }, out code);
                    Assert(code == 500 && res.errorCode == "EQUIP_OUTCOME_UNKNOWN", "async compensation armed");
                }
                finally { stop.Set(); thread.Join(); }
            }
            string reason = exec.EquipReconciliationReason;
            rt.StepAsyncFrame();
            var counter = rt.GetType().GetField("statReadCallCount", BindingFlags.NonPublic | BindingFlags.Instance);
            int reads = (int)counter.GetValue(rt);
            var snapshot = rt.CaptureSnapshot();
            snapshot.writeProtection = exec.GetWriteProtectionState();
            Assert(snapshot.writeProtection.equipWriteBlocked && snapshot.writeProtection.equipReconciliationReason == reason,
                "snapshot copies published protection");
            snapshot.writeProtection.equipReconciliationReason = null;
            var health = exec.GetWriteProtectionState();
            Assert(health.equipWriteBlocked && health.equipReconciliationReason == reason &&
                exec.EquipReconciliationReason == reason && (int)counter.GetValue(rt) == reads, "pure independent copies");
            Assert(exec.CheckPostCompensationEquipDrift() && exec.EquipReconciliationReason.StartsWith(
                "POST_COMPENSATION_ASYNC_DRIFT") && (int)counter.GetValue(rt) > reads, "explicit drift check remains live");
        }
    }
}
