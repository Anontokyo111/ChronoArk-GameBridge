using System;
using System.IO;
using System.Linq;
using ChronoArkGameBridge;

public static partial class CommandExecutorDynamicTests
{
    private static void Test_WorldEvidence()
    {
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
}
