using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using ChronoArkGameBridge;

public static partial class CommandExecutorDynamicTests
{
    private static void Test_WorldEvidence()
    {
        Run("WorldHistory_IsolatesReceiptsAndDropsNativeBindings", Test_WorldHistoryIsolation);
        Run("WorldHistory_DiskFailurePreservesTerminalResult", Test_WorldHistoryDiskFailure);
        Run("WorldHistory_ConcurrentDiskFailureCount", Test_WorldHistoryConcurrentFailures);
        Run("WorldHistory_CommandIdBoundariesAndReplay", Test_WorldHistoryCommandIds);

        var pairs = WorldEvidencePolicy.Pairs().OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var routes = WorldActionExecutor.SupportedWorldCommands.ToArray();
        Assert(pairs.Length > 0 && pairs.Distinct().Count() == pairs.Length, "Unique evidence contracts");
        Assert(!WorldEvidencePolicy.Accepts(null, true, "OK", "OK"), "Missing command");
        Assert(!WorldEvidencePolicy.Accepts(" ", true, "OK", "OK"), "Blank command");
        foreach (string row in pairs)
        {
            var fields = row.Split('\t');
            var command = fields[0];
            var kind = fields[1];
            Assert(routes.Contains(command) && WorldEvidencePolicy.Accepts(command, true, kind, kind), row);
            Assert(!WorldEvidencePolicy.Accepts(command, false, kind, kind), "Requires observation");
            Assert(!WorldEvidencePolicy.Accepts(command, true, kind, "UNRELATED"), "Wrong phase");
            foreach (string other in pairs.Select(x => x.Split('\t')[1]))
                if (!pairs.Contains(command + "\t" + other))
                    Assert(!WorldEvidencePolicy.Accepts(command, true, other, other), "Wrong command " + row);
        }
        // Exercise the actual finalizer, including the error receipt that stops a retry.
        var build = typeof(WorldActionExecutor).GetMethod("BuildCustomWorldResult",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        var request = new CommandRequest { commandType = "camp_item_select", commandId = "wrong-kind" };
        string wrong = "EVENT_ITEM_TAKEN";
        var decision = WorldActionExecutor.CustomSettleDecision.Succeeded(
            CommandStatus.Succeeded, wrong, "done", "fixture", null, wrong);
        object[] args = { request, 0L, new WorldActionExecutor.WorldTriggerResult(), null, decision, 0 };
        var receipt = (CommandResultDto)build.Invoke(null, args);
        Assert((int)args[5] == 500 && !receipt.ok && !receipt.retryable &&
            receipt.status == CommandStatus.OutcomeUnknown && receipt.errorCode == "ACTION_EVIDENCE_UNVERIFIED" &&
            !receipt.verification.effectObserved, "Wrong evidence must fail closed");
        var path = Environment.GetEnvironmentVariable("CHRONOARK_WORLD_PARITY_PATH");
        if (!string.IsNullOrEmpty(path)) File.WriteAllLines(path, pairs);
    }

    private static void Test_WorldHistoryIsolation()
    {
        // ReferenceEquals avoids Unity's native overloaded null comparison.
        var collider = (UnityEngine.BoxCollider2D)FormatterServices.GetUninitializedObject(typeof(UnityEngine.BoxCollider2D));
        var skill = (Skill)FormatterServices.GetUninitializedObject(typeof(Skill));
        var action = new WorldActionDto { commandType = "move", label = "camp", campApproach = collider };
        var coords = new List<int> { 2, 3 };
        action.payload["x"] = 2;
        action.payload["coords"] = coords;
        var world = new WorldSnapshotDto
        {
            sceneMode = "camp",
            party = { new PartyMemberDto { stats = new CharacterStatsDto { maxHp = 42 } } },
            availableWorldActions = { action },
            selectSkill = new ModalSelectionDto { options = { new ModalOptionDto { name = "A", worldSkill = skill } } }
        };
        var history = new CommandHistoryStore(null);
        string original = StateSerializer.SerializeObject(world);
        // The audit seam receives the stored object before a lookup can clone it again.
        CommandResultDto stored = null;
        history.DiskPersistOverride = receipt => stored = receipt;
        history.Upsert(new CommandResultDto { commandId = "camp", worldSnapshot = world }, true);
        Assert(stored != null && !ReferenceEquals(stored.worldSnapshot, world) &&
            ReferenceEquals(stored.worldSnapshot.availableWorldActions.Single().campApproach, null) &&
            ReferenceEquals(stored.worldSnapshot.selectSkill.options[0].worldSkill, null), "Bindings retained at write time");
        Assert(ReferenceEquals(action.campApproach, collider) && ReferenceEquals(world.selectSkill.options[0].worldSkill, skill),
            "History must leave live bindings intact");

        world.sceneMode = "field";
        world.party[0].stats.maxHp = 1;
        coords.Clear();
        action.label = "changed";
        action.payload["x"] = 0;
        CommandResultDto found;
        Assert(history.TryGet("camp", out found), "Missing world receipt");
        var copy = found.worldSnapshot;
        var move = copy.availableWorldActions.Single();
        Assert(ReferenceEquals(move.campApproach, null) && ReferenceEquals(copy.selectSkill.options[0].worldSkill, null),
            "History retained live bindings");
        Assert(StateSerializer.SerializeObject(copy) == original && (int)move.payload["x"] == 2 &&
            ((List<int>)move.payload["coords"]).Count == 2, "Live edits leaked into the stored receipt");
        copy.party.Clear();
        move.payload.Clear();
        Assert(history.TryGet("camp", out found) && StateSerializer.SerializeObject(found.worldSnapshot) == original,
            "Edits to a lookup must not affect subsequent reads");
    }

    private static void Test_WorldHistoryDiskFailure()
    {
        string file = Path.GetTempFileName(); // A regular file cannot be the parent of commands.jsonl.
        try
        {
            var history = new CommandHistoryStore(file);
            var result = new CommandResultDto { commandId = "disk", status = CommandStatus.Succeeded,
                ok = true, completedAt = 42, worldSnapshot = new WorldSnapshotDto { sequence = 17 } };
            history.Upsert(result, false);
            Assert(history.DiskWriteFailureCount == 0 && history.LastDiskWriteError == null, "No audit requested");
            history.Upsert(result, true);
            CommandResultDto found;
            Assert(history.TryGet("disk", out found) && found.ok && found.status == CommandStatus.Succeeded &&
                found.completedAt == 42 && found.worldSnapshot.sequence == 17, "Disk failure lost terminal evidence");
            Assert(history.DiskWriteFailureCount == 1 && !string.IsNullOrEmpty(history.LastDiskWriteError) &&
                !history.LastDiskWriteError.Contains(file), "Missing or path-bearing audit diagnostic");
            history.UpsertMinimalFallback("fallback", "move", CommandStatus.Failed, false, "TEST",
                ExecutionStage.Completed, 1, 2, "failed");
            Assert(history.DiskWriteFailureCount == 2 && history.TryGet("fallback", out found) &&
                found.errorCode == "TEST", "Fallback audit loss must also be counted");
        }
        finally { File.Delete(file); }
    }

    private static void Test_WorldHistoryConcurrentFailures()
    {
        var history = new CommandHistoryStore(null);
        history.DiskPersistOverride = _ => { throw new IOException("disk full"); };
        Parallel.For(0, 64, i => history.Upsert(new CommandResultDto { commandId = "audit-" + i }, true));
        Assert(history.DiskWriteFailureCount == 64 && history.LastDiskWriteError.Contains("IOException"),
            "Concurrent audit losses must all be counted");
        history.DiskPersistOverride = _ => { throw new UnauthorizedAccessException(); };
        history.Upsert(new CommandResultDto { commandId = "last" }, true);
        Assert(history.DiskWriteFailureCount == 65 && history.LastDiskWriteError.Contains("UnauthorizedAccessException"),
            "Latest audit error must replace the previous summary");
    }

    private static void Test_WorldHistoryCommandIds()
    {
        string limit = new string('a', 256);
        foreach (string id in new[] { "x", "d01-0", "cli:测试 / #1_2.3", Guid.NewGuid().ToString(), limit })
            Assert(BridgeProtocol.IsValidNewCommandId(id) && PlayReq(id, 1).commandId == id, "Valid ID changed");

        var history = new CommandHistoryStore(null, 1);
        var executor = new CommandExecutor(new MainThreadDispatcher(), null, null, null, history, null, null);
        history.Upsert(new CommandResultDto { commandId = limit }, false);
        foreach (string id in new[] { null, "", limit + "b", "a\0b", "a\r\nb", "a\t", "x\u007f", "\u0085" })
        {
            Assert(!BridgeProtocol.IsValidNewCommandId(id), "Invalid ID accepted");
            int code;
            var rejected = executor.Execute(PlayReq(id, 1), CancellationToken.None, out code);
            Assert(code == 400 && rejected.status == CommandStatus.Rejected &&
                rejected.executionStage == ExecutionStage.NotStarted && !executor.IsHistoryDegraded,
                "Reject before history registration or execution");
            bool refused = false;
            try { history.Upsert(new CommandResultDto { commandId = id }, false); }
            catch (ArgumentException) { refused = true; }
            Assert(refused, "Direct history writes must check the ID too");
        }
        CommandResultDto found;
        Exception error;
        bool fallbackRefused = false;
        try
        {
            history.UpsertMinimalFallback(limit + "b", "move", CommandStatus.Failed, false, "TEST",
                ExecutionStage.Completed, 1, 2, "failed");
        }
        catch (ArgumentException) { fallbackRefused = true; }
        Assert(fallbackRefused && history.TryGetDetailed(limit + "b", out found, out error) == HistoryLookupStatus.NotFound,
            "Fallback must not register an oversized ID");
        Assert(history.TryGet(limit, out found), "Invalid IDs displaced an existing receipt");
        history.Upsert(new CommandResultDto { commandId = "next" }, false);
        Assert(history.TryGetDetailed(limit, out found, out error) == HistoryLookupStatus.Evicted,
            "Evicting a full receipt must never forget its ID");
    }
}
