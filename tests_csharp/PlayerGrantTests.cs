using System;
using System.IO;
using System.Net;
using System.Threading;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ChronoArkGameBridge;

public static partial class CommandExecutorDynamicTests
{
    private static void Test_HealthActiveSaveSlot()
    {
        var active = new ActiveSaveSlotDto { index = 2, slotName = "Save3" };
        var health = new HealthDto { activeSaveSlot = HealthDto.CanonicalSlotName(active) };
        var json = JObject.Parse(StateSerializer.SerializeObject(health));
        Assert((string)json["activeSaveSlot"] == "Save3" && health.writeSlot == null, "read-only slot");
        health.activeSaveSlot = HealthDto.CanonicalSlotName(null);
        json = JObject.Parse(StateSerializer.SerializeObject(health));
        Assert(json["activeSaveSlot"] != null && json["activeSaveSlot"].Type == JTokenType.Null,
            "an inactive slot must be explicit on the wire");
        active.slotName = "Save03";
        Assert(HealthDto.CanonicalSlotName(active) == null, "noncanonical name");
        active.slotName = "Save2";
        Assert(HealthDto.CanonicalSlotName(active) == null, "mismatched index");
        active.index = -1;
        active.slotName = "Save0";
        Assert(HealthDto.CanonicalSlotName(active) == null, "negative index");
    }

    private static void Test_PlayerGrant()
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var grant = new PlayerGrant(dir, "session-a");
        grant.Bind(18765);
        var active = new ActiveSaveSlotDto { slotName = "Save3", index = 2 };
        string file = Path.Combine(dir, "control-18765.key");
        try
        {
            Assert(!new HealthDto().devQaBuild && !(bool)JObject.FromObject(new HealthDto())["devQaBuild"],
                "shipping health must report production");
            Assert(typeof(PlayerGrant).GetMethod("TryQaGrant", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic) == null, "no QA grant path in production");
            Assert(!grant.Accepts(null) && !grant.Accepts("") && !grant.Accepts("key"), "read only");
            grant.Grant(active);
            var record = JObject.Parse(File.ReadAllText(file));
            string key = (string)record["token"];
            Assert((string)record["sessionId"] == "session-a" && (int)record["httpPort"] == 18765 &&
                (string)record["writeSlot"] == "Save3" && (string)record["grantId"] == grant.GrantId, "metadata");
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
    private static void Test_GrantRotation()
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var first = new PlayerGrant(dir, "old");
        var next = new PlayerGrant(dir, "new");
        string file = Path.Combine(dir, "control-18766.key");
        var slot = new ActiveSaveSlotDto { slotName = "Save1", index = 0 };
        try
        {
            first.Bind(18766);
            first.Grant(slot);
            string old = (string)JObject.Parse(File.ReadAllText(file))["token"];
            next.Bind(18766);
            Assert(!File.Exists(file), "retire stale file");
            next.Grant(slot);
            first.Revoke();
            var record = JObject.Parse(File.ReadAllText(file));
            Assert((string)record["sessionId"] == "new" && next.Allows((string)record["token"], slot)
                && !next.Accepts(old), "new instance owns key");
        }
        finally { first.Revoke(); next.Revoke(); if (Directory.Exists(dir)) Directory.Delete(dir); }
    }

    private static int GrantPost(int port, string key)
    {
        var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + "/action");
        req.Method = "POST";
        req.Proxy = null;
        req.Timeout = 5000;
        req.Headers["X-GameBridge-Control"] = key;
        req.ContentType = "application/json";
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(
            PlayReq(Guid.NewGuid().ToString("N"), 1, timeoutMs: 500)));
        req.ContentLength = bytes.Length;
        using (var stream = req.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
        try { using (var response = (HttpWebResponse)req.GetResponse()) return (int)response.StatusCode; }
        catch (WebException ex)
        {
            if (ex.Response == null) throw;
            using (var response = (HttpWebResponse)ex.Response) return (int)response.StatusCode;
        }
    }

    private static void CheckPersistentGrant(int port, string key)
    {
        using (var tcp = new System.Net.Sockets.TcpClient("127.0.0.1", port))
        {
            tcp.ReceiveTimeout = 5000;
            var stream = tcp.GetStream();
            var reader = new StreamReader(stream, System.Text.Encoding.ASCII);
            string host = " HTTP/1.1\r\nHost: 127.0.0.1:" + port + "\r\n";
            string body = JsonConvert.SerializeObject(PlayReq(Guid.NewGuid().ToString("N"), 1, timeoutMs: 500));
            foreach (string request in new[] {
                "GET /health" + host + "\r\n",
                "POST /action" + host + "Connection: close\r\nX-GameBridge-Control: " + key +
                    "\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\n\r\n" + body })
            {
                byte[] bytes = System.Text.Encoding.ASCII.GetBytes(request);
                stream.Write(bytes, 0, bytes.Length);
                string status = reader.ReadLine();
                Assert(status != null && status.StartsWith("HTTP/1.1 200"), "same socket: " + status);
                int length = -1;
                string line;
                while (!String.IsNullOrEmpty(line = reader.ReadLine()))
                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        length = Int32.Parse(line.Split(':')[1]);
                Assert(length > 0 && reader.ReadBlock(new char[length], 0, length) == length, "complete response");
            }
        }
    }

    private static void Test_GrantListeners()
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var slot = new ActiveSaveSlotDto { slotName = "Save3", index = 2 };
        var disp = new MainThreadDispatcher();
        var stop = new ManualResetEventSlim(false);
        var thread = new Thread(() => { while (!stop.IsSet) { disp.Drain(); Thread.Sleep(2); } });
        var servers = new List<LocalHttpServer>();
        thread.Start();
        try
        {
            var keys = new List<string>();
            // Use only listeners we actually own, including when the game holds the default port.
            for (int i = 0; i < 2; i++)
            {
                int port = 0;
                var hist = new CommandHistoryStore(null);
                var exec = new CommandExecutor(disp, null, null, null, hist,
                    (ms, fr) => WithTurnModal(MakeSnap(105, "h105", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 2 }),
                        "SelectSkillList", BattleActionGate.SkillModalReason, "opt_3"), null,
                    (req, play, ms, fr, trk) => {
                        Assert(req.CheckGrant != null && req.CheckGrant(), "main thread grant");
                        trk.SetStage(ExecutionStage.Triggered);
                        return CommandExecutor.TriggerOutcome.Success(MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }));
                    }, 1000, 15, scriptedProgressOverride: BoundUse);
                var server = new LocalHttpServer(disp, exec, hist, null, () => new HealthDto { httpPort = port }, null, null, null,
                    msg => Console.WriteLine(msg), () => slot) { Grant = new PlayerGrant(dir, "instance-" + i) };
                servers.Add(server);
                Assert(server.Start(28765), "start test listener");
                port = server.BoundPort;
                Assert(port >= 28765 && (i == 0 || port > servers[0].BoundPort), "distinct fallback port");
                server.Grant.Grant(slot);
                var record = JObject.Parse(File.ReadAllText(Path.Combine(dir, "control-" + port + ".key")));
                keys.Add((string)record["token"]);
                CheckPersistentGrant(port, (string)record["token"]);
            }
            Assert(GrantPost(servers[1].BoundPort, keys[0]) == 403 && GrantPost(servers[0].BoundPort, keys[1]) == 403, "wrong instance");
            servers[1].Grant.Revoke();
            Assert(GrantPost(servers[1].BoundPort, keys[1]) == 403 && GrantPost(servers[0].BoundPort, keys[0]) == 200, "isolated revoke");
        }
        finally
        {
            foreach (var server in servers) server.Stop();
            stop.Set();
            thread.Join(1000);
            if (Directory.Exists(dir)) Directory.Delete(dir);
        }
    }
}
