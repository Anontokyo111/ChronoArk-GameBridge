using System;
using System.IO;
using ChronoArkGameBridge;

public static partial class CommandExecutorDynamicTests
{
    private static void Test_PlayerGrant()
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var grant = new PlayerGrant(dir);
        var active = new ActiveSaveSlotDto { slotName = "Save3", index = 2 };
        string file = Path.Combine(dir, "control-18765.key");
        try
        {
            Assert(!grant.Accepts(null) && !grant.Accepts("") && !grant.Accepts("key"), "read only");
            grant.Grant(active);
            string key = File.ReadAllText(file);
            Assert(grant.Allows(key, active) && !grant.Allows(key, null), "bound");
            Assert(!grant.Allows(key, new ActiveSaveSlotDto { slotName="Save2", index=1 }), "different slot");
            Assert(!grant.Allows(key, new ActiveSaveSlotDto { slotName="Save3", index=1 }), "inconsistent slot");
            grant.Revoke();
            Assert(!File.Exists(file) && !grant.Allows(key, active), "revoked");
            grant.Grant(active);
            Assert(!grant.Allows(key, active), "old grant must stay revoked");
        }
        finally
        {
            grant.Revoke();
            if (Directory.Exists(dir)) Directory.Delete(dir);
        }
    }
}
