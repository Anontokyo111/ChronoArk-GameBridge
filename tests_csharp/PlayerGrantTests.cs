using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ChronoArkGameBridge;

public static partial class CommandExecutorDynamicTests
{
    private static void RegisterHostConcurrencyTests()
    {
        Run("ControlRace_BattleTakeoverAfterQueue", () => TestQueuedControl(false, false, false));
        Run("ControlRace_BattleTakeoverDuringValidation", () => TestBattleControlBoundary(false));
        Run("ControlRace_BattleTakeoverAfterClick", () => TestBattleControlBoundary(true));
        Run("ControlRace_BattleHandbackKeepsOldIntentDead", () => TestQueuedControl(false, true, false));
        Run("ControlRace_DirectWorldHandback", () => TestQueuedControl(true, true, false));
        Run("ControlRace_RevokedGrantIsDistinct", () => TestQueuedControl(false, false, true));
        Run("ControlRace_TakeoverDuringSlotRead", TestSlotReadTakeover);
        Run("ControlRace_FilePulseWhileQueued", TestControlMarkerPulse);
        Run("ControlRace_HttpTakeoverAndHandbackDuringBody", () => TestHttpControlAdmission(false));
        Run("ControlRace_HttpAlreadyHeldAtAdmission", () => TestHttpControlAdmission(true));
        Run("ControlRace_StaleUploadDuringFreshLease", TestStaleUploadDuringFreshLease);
        Run("DispatcherRace_ShutdownCasBeforeTimeout", () => TestCancelledPublisher(false));
        Run("DispatcherRace_ShutdownCasBeforeTokenCancellation", () => TestCancelledPublisher(true));
        Run("BattleLease_CallbackStopsFirst", () => TestBattleLease(true));
        Run("BattleLease_ReceiptStoredFirst", () => TestBattleLease(false));
        Run("HostRace_StopBetweenCheckAndAcceptThenRestart", TestAcceptShutdownWindow);
        Run("HostRace_LogSinkShutdownDoesNotEscape", TestLogShutdown);
        Run("Backpressure_DispatcherFullAndDrainBudget", TestDispatcherBackpressure);
        Run("Backpressure_HttpReservedRoutesAndRecovery", TestHttpBackpressure);
        Run("Backpressure_BodyDeadlineAndSizeLimit", TestBodyDeadline);
        Run("Backpressure_StopInterruptsPendingBody", TestPendingBodyCancellation);
    }

    private static int RandomTestPort()
    {
        // Keep the entire fallback range inside the dynamic port range.
        return new Random(Guid.NewGuid().GetHashCode()).Next(49152, 65536 - BridgeProtocol.MaxPortFallbackAttempts);
    }

    private static void TestDispatcherBackpressure()
    {
        var disp = new MainThreadDispatcher();
        var server = new LocalHttpServer(disp, null, null, null, null, () => new DecisionSnapshotDto(), null, null, null);
        var readers = new List<Task>();
        int ran = 0;
        var cancel = new CancellationTokenSource();
        try
        {
            for (int i = 0; i < MainThreadDispatcher.MaxPendingReads; i++)
            {
                var token = i == 0 ? cancel.Token : CancellationToken.None;
                readers.Add(Task.Factory.StartNew(() =>
                {
                    try { disp.Invoke(() => ++ran, 10000, token); }
                    catch (OperationCanceledException) { Assert(token.IsCancellationRequested, "cancelled reader"); }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
                Assert(SpinWait.SpinUntil(() => disp.PendingCount == readers.Count, 2000), "read queued");
            }
            try
            {
                disp.Invoke(() => ++ran, 0, CancellationToken.None);
                Assert(false, "full read queue accepted another callback");
            }
            catch (DispatchQueueFullException) { }
            Assert(server.Start(RandomTestPort()), "start listener with full dispatcher");
            CheckHostResponse(SendHostRequest(server.BoundPort, "GET /decision-snapshot"), 429, "SERVER_BUSY");
            var command = Task.Run(() => disp.InvokeCancellable(() =>
            {
                Assert(ran == 0, "command gets the reserved slot first");
                cancel.Cancel();
                return ++ran;
            }, 5000, CancellationToken.None, null));
            Assert(SpinWait.SpinUntil(() => disp.PendingCount == readers.Count + 1, 2000), "reserved capacity");
            disp.Drain();
            Assert(command.Wait(1000) && command.Result.Kind == DispatchResultKind.Completed &&
                Task.WaitAll(readers.ToArray(), 1000) && ran == MainThreadDispatcher.MaxActionsPerFrame &&
                disp.PendingCount == 0, "one cancelled entry must not cost a live callback its frame");
            for (int i = 0; i < MainThreadDispatcher.MaxPendingReads * 2; i++)
                Assert(disp.InvokeCancellable(() => ++ran, 0, CancellationToken.None, null, highPriority: false).Kind ==
                    DispatchResultKind.CancelledBeforeStart && disp.PendingCount == 0, "timeout returns capacity without Drain");
        }
        finally
        {
            server.Stop();
            disp.StopAccepting();
            cancel.Dispose();
        }
    }

    private static TcpClient SendHostRequest(int port, string route, string headers = "", string body = "")
    {
        var tcp = new TcpClient("127.0.0.1", port) { ReceiveTimeout = 6000, SendTimeout = 2000 };
        try
        {
            byte[] bytes = System.Text.Encoding.ASCII.GetBytes(route + " HTTP/1.1\r\nHost: 127.0.0.1:" +
                port + "\r\nConnection: close\r\n" + headers + "\r\n" + body);
            tcp.GetStream().Write(bytes, 0, bytes.Length);
            return tcp;
        }
        catch { tcp.Close(); throw; }
    }

    private static JObject CheckHostResponse(TcpClient tcp, int code, string error = null)
    {
        using (tcp)
        using (var reader = new StreamReader(tcp.GetStream()))
        {
            string status = reader.ReadLine();
            Assert(status != null && status.StartsWith("HTTP/1.1 " + code + " "), "expected " + code + ", got " + status);
            while (!String.IsNullOrEmpty(reader.ReadLine())) { }
            var json = JObject.Parse(reader.ReadToEnd());
            if (error != null) Assert((string)json["errorCode"] == error, "expected " + error + ", got " + json);
            if (code == 429) Assert((bool)json["retryable"], "busy is retryable");
            return json;
        }
    }

    private static void TestHttpControlAdmission(bool initiallyHeld)
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var dispatcher = new MainThreadDispatcher();
        var slot = new ActiveSaveSlotDto { slotName = "Save3", index = 2 };
        int accepts = 0, triggers = 0, held = initiallyHeld ? 1 : 0;
        CommandExecutor executor = null;
        var server = GrantTestServer(dispatcher, slot, dir, "admission", e => executor = e,
            () => Interlocked.Increment(ref triggers));
        executor.HumanControlRequested = () => Volatile.Read(ref held) != 0;
        server.BeforeAccept = () => Interlocked.Increment(ref accepts);
        try
        {
            Assert(server.Start(RandomTestPort()), "start isolated admission listener");
            int port = server.BoundPort;
            server.Grant.Grant(slot);
            string key = (string)JObject.Parse(File.ReadAllText(Path.Combine(dir, "control-" + port + ".key")))["token"];
            var request = PlayReq("slow-intent", 1, timeoutMs: 500);
            request.Admission = new ControlAdmission(1234, true);
            var wire = JObject.Parse(StateSerializer.SerializeObject(request));
            Assert(wire["Admission"] == null, "control context is server-only");
            wire["Admission"] = new JObject { { "Generation", 1 }, { "Held", false } };
            string body = wire.ToString(Formatting.None);
            string headers = "X-GameBridge-Control: " + key + "\r\nContent-Length: " + body.Length + "\r\n";
            using (var tcp = SendHostRequest(port, "POST /action", headers, "{"))
            {
                // The next GetContext cannot start until Admit has returned for this connection.
                Assert(SpinWait.SpinUntil(() => Volatile.Read(ref accepts) >= 2, 1500), "admitted partial body");
                if (!initiallyHeld)
                {
                    Volatile.Write(ref held, 1);
                    Assert(executor.HumanControl, "takeover observed before handback");
                }
                Volatile.Write(ref held, 0);
                Assert(!executor.HumanControl, "control returned before body completion");
                byte[] tail = System.Text.Encoding.ASCII.GetBytes(body.Substring(1));
                tcp.GetStream().Write(tail, 0, tail.Length);
                var rejected = CheckHostResponse(tcp, 409, "HUMAN_CONTROL");
                Assert(!(bool)rejected["retryable"] && (string)rejected["status"] == CommandStatus.Rejected,
                    "stale upload is terminal");
            }
            var replay = CheckHostResponse(SendHostRequest(port, "POST /action", headers, body), 200, "HUMAN_CONTROL");
            Assert((bool)replay["duplicate"] && !executor.IsActionInFlight && dispatcher.PendingCount == 0 &&
                triggers == 0, "no dispatch or retry across handback");
            var fresh = Task.Run(() => GrantPost(port, key));
            Assert(SpinWait.SpinUntil(() => { dispatcher.Drain(); return fresh.IsCompleted; }, 4000) &&
                fresh.Result == 200 && triggers == 1, "fresh intent retains grant and executes once");
        }
        finally
        {
            server.Stop();
            dispatcher.StopAccepting();
            if (Directory.Exists(dir)) Directory.Delete(dir);
        }
    }

    private static void TestStaleUploadDuringFreshLease()
    {
        var dispatcher = new MainThreadDispatcher();
        var history = new CommandHistoryStore(null);
        int calls = 0, freshStatus = 0, staleStatus = 0, status;
        var executor = new CommandExecutor(dispatcher, null, null, null, history, null, null,
            (r, play, ms, frames, tracker) => { calls++; return null; }, 5000, 10);
        var stale = PlayReq("late-upload", 1);
        stale.Admission = new ControlAdmission(executor.ControlGeneration, false);
        executor.InvalidateControl();
        var fresh = PlayReq("fresh-owner", 1);
        fresh.CheckGrant = () => false;
        var owner = Task.Run(() => executor.Execute(fresh, CancellationToken.None, out freshStatus));
        Assert(SpinWait.SpinUntil(() => dispatcher.PendingCount == 1, 2000), "fresh owner queued");
        using (var storing = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            history.BeforeMemoryUpsertHook = (id, terminal) =>
            {
                if (id != stale.commandId || !terminal) return;
                storing.Set();
                release.Wait(5000);
            };
            var upload = Task.Run(() => executor.Execute(stale, CancellationToken.None, out staleStatus));
            try
            {
                Assert(storing.Wait(2000) && executor.ActiveCommandId == fresh.commandId,
                    "stale body must not claim or release the fresh lease");
                dispatcher.Drain();
                Assert(owner.Wait(2000) && freshStatus == 403 && owner.Result.errorCode == "PLAYER_GRANT_REQUIRED",
                    "the owner retains its own grant result");
                var collision = executor.Execute(PlayReq(stale.commandId, 1), CancellationToken.None, out status);
                Assert(status == 409 && collision.errorCode == "HUMAN_CONTROL" && !collision.retryable &&
                    !executor.IsActionInFlight, "old ID stays blocked while its receipt is pending");
            }
            finally { release.Set(); }
            Assert(upload.Wait(2000) && staleStatus == 409 && upload.Result.errorCode == "HUMAN_CONTROL",
                "a stale upload cannot receive retryable ACTION_IN_FLIGHT");
            var replay = executor.Execute(PlayReq(stale.commandId, 1), CancellationToken.None, out status);
            Assert(replay.duplicate && replay.errorCode == "HUMAN_CONTROL" && dispatcher.PendingCount == 0 && calls == 0,
                "stale receipt survives owner completion");
        }
    }

    private static void TestHttpBackpressure()
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var disp = new MainThreadDispatcher();
        var slot = new ActiveSaveSlotDto { slotName = "Save3", index = 2 };
        var server = GrantTestServer(disp, slot, dir, "load");
        var clients = new List<TcpClient>();
        int workers, io;
        ThreadPool.GetMinThreads(out workers, out io);
        try
        {
            // Do not depend on the test machine's pool ramp-up speed.
            ThreadPool.SetMinThreads(Math.Max(workers, LocalHttpServer.MaxConcurrentReads + 3), io);
            Assert(server.Start(RandomTestPort()), "start load listener");
            int port = server.BoundPort;
            server.Grant.Grant(slot);
            string key = (string)JObject.Parse(File.ReadAllText(Path.Combine(dir, "control-" + port + ".key")))["token"];
            for (int i = 0; i < LocalHttpServer.MaxConcurrentReads; i++)
                clients.Add(SendHostRequest(port, "GET /decision-snapshot"));
            Assert(SpinWait.SpinUntil(() => disp.PendingCount == clients.Count, 2500), "snapshot workers blocked");
            CheckHostResponse(SendHostRequest(port, "GET /world-snapshot"), 429, "SERVER_BUSY");
            using (var health = SendHostRequest(port, "GET /health"))
            {
                Assert(SpinWait.SpinUntil(() => disp.PendingCount == clients.Count + 1, 1000), "reserved health worker");
                CheckHostResponse(SendHostRequest(port, "GET /result/missing"), 404, "COMMAND_NOT_FOUND");
                disp.Drain();
                CheckHostResponse(health, 200);
            }
            foreach (var client in clients) CheckHostResponse(client, 200);
            var recovery = Task.Run(() => CheckPersistentGrant(port, key));
            Assert(SpinWait.SpinUntil(() => { disp.Drain(); return recovery.IsCompleted; }, 4000) &&
                recovery.Wait(1000) && disp.PendingCount == 0, "health then authorized action on one connection");
            using (var retry = SendHostRequest(port, "GET /decision-snapshot"))
            {
                Assert(SpinWait.SpinUntil(() => disp.PendingCount == 1, 2000), "read slot released");
                disp.Drain();
                CheckHostResponse(retry, 200);
            }
        }
        finally
        {
            server.Stop();
            disp.StopAccepting();
            foreach (var client in clients) client.Close();
            ThreadPool.SetMinThreads(workers, io);
            if (Directory.Exists(dir)) Directory.Delete(dir);
        }
    }

    private static void TestBodyDeadline()
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var disp = new MainThreadDispatcher();
        var slot = new ActiveSaveSlotDto { slotName = "Save3", index = 2 };
        var server = GrantTestServer(disp, slot, dir, "slow");
        int accepts = 0;
        server.BeforeAccept = () => Interlocked.Increment(ref accepts);
        var clients = new List<TcpClient>();
        try
        {
            Assert(server.Start(RandomTestPort()), "start slow-body listener");
            int port = server.BoundPort;
            server.Grant.Grant(slot);
            string key = (string)JObject.Parse(File.ReadAllText(Path.Combine(dir, "control-" + port + ".key")))["token"];
            string auth = "X-GameBridge-Control: " + key + "\r\n";
            for (int i = 0; i < LocalHttpServer.MaxConcurrentActions; i++)
                clients.Add(SendHostRequest(port, "POST /action", auth + "Content-Length: 10\r\n", "{"));
            Assert(SpinWait.SpinUntil(() => Volatile.Read(ref accepts) > clients.Count, 1500), "slow uploads admitted");
            CheckHostResponse(SendHostRequest(port, "POST /action", auth + "Content-Length: 2\r\n", "{}"), 429, "SERVER_BUSY");
            foreach (var client in clients) CheckHostResponse(client, 408, "BODY_READ_TIMEOUT");
            CheckHostResponse(SendHostRequest(port, "POST /action", auth + "Content-Length: 16385\r\n"), 413, "PAYLOAD_TOO_LARGE");
            CheckHostResponse(SendHostRequest(port, "POST /action", auth + "Transfer-Encoding: chunked\r\n",
                "4001\r\n" + new string(' ', 16385) + "\r\n0\r\n\r\n"), 413, "PAYLOAD_TOO_LARGE");
            CheckHostResponse(SendHostRequest(port, "POST /action", auth + "Content-Length: 16384\r\n",
                new string(' ', 16383) + "{"), 400, "INVALID_JSON");
            Assert(disp.PendingCount == 0, "partial and invalid bodies never dispatch");
        }
        finally
        {
            server.Stop();
            foreach (var client in clients) client.Close();
            if (Directory.Exists(dir)) Directory.Delete(dir);
        }
    }

    private sealed class PendingBodyStream : MemoryStream
    {
        internal readonly TaskCompletionSource<int> Pending = new TaskCompletionSource<int>();
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
        {
            // Simulate an HttpListener implementation that ignores cancellation during I/O.
            return Pending.Task;
        }
    }

    private static void TestPendingBodyCancellation()
    {
        using (var stream = new PendingBodyStream())
        using (var stop = new CancellationTokenSource())
        {
            var body = LocalHttpServer.ReadBoundedBody(stream, 1, stop.Token);
            Assert(!body.IsCompleted, "waiting on body");
            stop.Cancel();
            Assert(SpinWait.SpinUntil(() => body.IsCompleted, 1000) && body.IsCanceled && !stream.Pending.Task.IsCompleted,
                "shutdown releases the handler before the I/O completes");
            stream.Pending.SetResult(0);
        }
    }

    private static void AssertControlRejection(CommandResultDto receipt, CommandRequest request)
    {
        Assert(!receipt.ok && receipt.status == CommandStatus.Rejected && receipt.errorCode == "HUMAN_CONTROL" &&
            receipt.executionStage == ExecutionStage.NotStarted && receipt.snapshot == null &&
            receipt.worldSnapshot == null && receipt.verification == null && receipt.lastObservedSequence == null &&
            !receipt.retryable && !receipt.retryRequiresNewCommandId && receipt.commandId == request.commandId &&
            receipt.commandType == request.commandType && receipt.requestFingerprint == BridgeProtocol.ComputeRequestFingerprint(request),
            "only a snapshot-free NOT_STARTED rejection proves no native write: " + request.commandType);
    }

    private static void TestBattleControlBoundary(bool clicked)
    {
        var dispatcher = new MainThreadDispatcher();
        var before = MakeSnap(100, "h100", true, "READY", new List<int>());
        var request = new CommandRequest { protocolVersion = BridgeProtocol.ProtocolVersion,
            commandId = "control-boundary", commandType = "end_turn", expectedSequence = 100 };
        int status = 0, captures = 0;
        CommandExecutor executor = null;
        executor = new CommandExecutor(dispatcher, null, null, null, new CommandHistoryStore(null),
            (ms, frames) => { captures++; executor.InvalidateControl(); return before; }, null,
            clicked ? (Func<CommandRequest, bool, int, int, CommandExecutor.ExecutionTracker, CommandExecutor.TriggerOutcome>)
                ((r, play, ms, frames, tracker) =>
                {
                    tracker.SetBeforeSnapshot(before);
                    tracker.SetStage(ExecutionStage.SideEffectPossible);
                    return CommandExecutor.TriggerOutcome.Reject(409, "HUMAN_CONTROL", "after click", false, before);
                }) : null, 3000, 10);
        var owner = Task.Run(() => executor.Execute(request, CancellationToken.None, out status));
        Assert(SpinWait.SpinUntil(() => dispatcher.PendingCount == 1, 2000), "queued before validation");
        dispatcher.Drain();
        Assert(owner.Wait(2000), "battle dispatch completed");
        var receipt = owner.Result;
        if (clicked)
            Assert(status == 504 && receipt.status == CommandStatus.OutcomeUnknown && !receipt.retryable &&
                receipt.executionStage == ExecutionStage.SideEffectPossible && receipt.snapshot != null,
                "a denial after a possible click cannot prove non-execution");
        else
        {
            Assert(status == 409 && captures == 1, "hold arrived after the initial write check");
            AssertControlRejection(receipt, request);
        }
    }

    private static void TestQueuedControl(bool world, bool handback, bool revoke)
    {
        var dispatcher = new MainThreadDispatcher();
        var history = new CommandHistoryStore(null);
        int triggers = 0, status = 0;
        bool held = false, allowed = true;
        var direct = new WorldActionExecutor(dispatcher, () => FrameSnapshot("title"), null);
        var executor = new CommandExecutor(dispatcher, null, null, null, history, null, null,
            (r, play, ms, frames, tracker) => { triggers++; return null; }, 3000, 10, worldExecutor: direct);
        executor.HumanControlRequested = () => held;
        var request = PlayReq("queued-control", 7);
        if (world) request.commandType = "title_open_saves";
        request.CheckGrant = () => allowed;
        var owner = Task.Run(() => executor.Execute(request, CancellationToken.None, out status));
        Assert(SpinWait.SpinUntil(() => dispatcher.PendingCount == 1, 2000), "queued before takeover");
        if (revoke) allowed = false;
        else
        {
            held = true;
            if (handback)
            {
                Assert(executor.HumanControl, "takeover observed by health");
                held = false;
                Assert(!executor.HumanControl, "player handed back before dispatch");
            }
        }
        dispatcher.Drain();
        Assert(owner.Wait(2000), "dispatch returned");
        var receipt = owner.Result;
        string reason = revoke ? "PLAYER_GRANT_REQUIRED" : "HUMAN_CONTROL";
        Assert(status == (revoke ? 403 : 409) && receipt.status == CommandStatus.Rejected &&
            receipt.errorCode == reason && !receipt.retryable && triggers == 0 && !executor.IsActionInFlight,
            "reject before native write with the original reason");
        held = false;
        allowed = true;
        var replay = executor.Execute(request, CancellationToken.None, out status);
        Assert(replay.duplicate && replay.errorCode == reason && dispatcher.PendingCount == 0,
            "handback or regrant cannot replay the interrupted request");
        if (!revoke)
        {
            AssertControlRejection(receipt, request);
            AssertControlRejection(replay, request);
        }
    }

    private static void TestSlotReadTakeover()
    {
        var dispatcher = new MainThreadDispatcher();
        int status = 0, triggers = 0;
        var executor = new CommandExecutor(dispatcher, null, null, null, new CommandHistoryStore(null),
            null, null, (r, play, ms, frames, tracker) => { triggers++; return null; }, 3000, 10);
        var request = PlayReq("slot-read", 1);
        request.CheckGrant = () => { executor.InvalidateControl(); return true; };
        var owner = Task.Run(() => executor.Execute(request, CancellationToken.None, out status));
        Assert(SpinWait.SpinUntil(() => dispatcher.PendingCount == 1, 2000), "queued before slot check");
        dispatcher.Drain();
        Assert(owner.Wait(2000) && status == 409 && owner.Result.errorCode == "HUMAN_CONTROL" && triggers == 0,
            "takeover inside the grant callback cannot reach the native command");
    }

    private static void TestControlMarkerPulse()
    {
        var dispatcher = new MainThreadDispatcher();
        int status = 0, triggers = 0;
        var executor = new CommandExecutor(dispatcher, null, null, null, new CommandHistoryStore(null),
            null, null, (r, play, ms, frames, tracker) => { triggers++; return null; }, 5000, 10);
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string hold = Path.Combine(directory, "human-offline.hold");
        Directory.CreateDirectory(directory);
        try
        {
            using (var observed = new ManualResetEventSlim())
            using (Plugin.WatchControlMarker(hold, () => { executor.InvalidateControl(); observed.Set(); }))
            {
                executor.HumanControlRequested = () => File.Exists(hold);
                var owner = Task.Run(() => executor.Execute(PlayReq("file-pulse", 1), CancellationToken.None, out status));
                Assert(SpinWait.SpinUntil(() => dispatcher.PendingCount == 1, 2000), "queued before file pulse");
                File.WriteAllText(hold, "test");
                File.Delete(hold);
                Assert(observed.Wait(3000) && !executor.HumanControl, "marker gone before main-thread check");
                dispatcher.Drain();
                Assert(owner.Wait(2000) && status == 409 && owner.Result.errorCode == "HUMAN_CONTROL" && triggers == 0,
                    "watcher invalidates a short takeover between polls");
            }
        }
        finally { File.Delete(hold); Directory.Delete(directory); }
    }

    private static void TestCancelledPublisher(bool cancelToken)
    {
        using (var claimed = new ManualResetEventSlim())
        using (var publish = new ManualResetEventSlim())
        using (var stop = new CancellationTokenSource())
        {
            var dispatcher = new MainThreadDispatcher();
            dispatcher.AfterShutdownCancellation = () => { claimed.Set(); publish.Wait(5000); };
            int status = 0, calls = 0;
            var executor = new CommandExecutor(dispatcher, null, null, null, new CommandHistoryStore(null),
                null, null, (r, play, ms, frames, tracker) => { calls++; return null; },
                cancelToken ? 4000 : 800, 10);
            var owner = Task.Run(() => executor.Execute(PlayReq("cancel-before-publish", 1), stop.Token, out status));
            Assert(SpinWait.SpinUntil(() => dispatcher.PendingCount == 1, 2000), "admitted");
            var shutdown = Task.Run(() => dispatcher.StopAccepting());
            try
            {
                Assert(claimed.Wait(2000), "shutdown won QUEUED -> CANCELLED");
                if (cancelToken) stop.Cancel();
                Assert(owner.Wait(2500) && !shutdown.IsCompleted && status == 503 &&
                    owner.Result.errorCode == "SHUTTING_DOWN" && owner.Result.executionStage == ExecutionStage.NotStarted &&
                    !executor.IsActionInFlight && calls == 0, "cancelled work owns no late cleanup");
            }
            finally { publish.Set(); shutdown.Wait(3000); }
            dispatcher.ResumeAccepting();
            dispatcher.Drain();
            Assert(calls == 0 && dispatcher.PendingCount == 0, "no orphan on resume");
        }
    }

    private static void TestBattleLease(bool callbackFirst)
    {
        using (var running = new ManualResetEventSlim())
        using (var finish = new ManualResetEventSlim())
        using (var storing = new ManualResetEventSlim())
        using (var publish = new ManualResetEventSlim())
        using (var cancel = new CancellationTokenSource())
        {
            var dispatcher = new MainThreadDispatcher();
            var history = new CommandHistoryStore(null);
            int writes = 0, status = 0, secondStatus;
            var request = PlayReq("late-battle", 1);
            string fingerprint = BridgeProtocol.ComputeRequestFingerprint(request);
            history.BeforeMemoryUpsertHook = (id, terminal) =>
            {
                if (!terminal || id != request.commandId) return;
                writes++;
                storing.Set();
                publish.Wait(5000);
            };
            var executor = new CommandExecutor(dispatcher, null, null, null, history, null, null,
                (r, play, ms, frames, tracker) =>
                {
                    tracker.SetStage(ExecutionStage.SideEffectPossible);
                    r.payload.cardInstanceId = 99;
                    running.Set();
                    finish.Wait(5000);
                    return null;
                }, callbackFirst ? 800 : 4000, 10);
            var owner = Task.Run(() => executor.Execute(request, cancel.Token, out status));
            Assert(SpinWait.SpinUntil(() => dispatcher.PendingCount == 1, 2000), "admitted battle");
            var native = Task.Run(() => dispatcher.Drain());
            try
            {
                Assert(running.Wait(2000), "running before interruption");
                if (!callbackFirst) cancel.Cancel();
                Assert(storing.Wait(2500), "registration paused before memory upsert");
                if (callbackFirst)
                {
                    finish.Set();
                    Assert(native.Wait(2000) && !owner.IsCompleted, "callback finished first");
                }
                else
                {
                    publish.Set();
                    Assert(owner.Wait(2000) && !native.IsCompleted, "receipt stored first");
                }
                var busy = executor.Execute(PlayReq("contender", 2), CancellationToken.None, out secondStatus);
                Assert(secondStatus == 409 && busy.errorCode == "ACTION_IN_FLIGHT" &&
                    executor.ActiveCommandId == request.commandId, "one condition alone cannot release");
            }
            finally { finish.Set(); publish.Set(); }
            Assert(owner.Wait(2000) && native.Wait(2000) && !executor.IsActionInFlight && writes == 1,
                "both conditions release exactly once");
            CommandResultDto stored;
            Assert(status == 504 && owner.Result.status == CommandStatus.OutcomeUnknown &&
                history.TryGet(request.commandId, out stored) && stored.requestFingerprint == fingerprint &&
                owner.Result.requestFingerprint == fingerprint, "immutable admission fingerprint survives mutation");
            Assert(executor.Execute(PlayReq(request.commandId, 1), CancellationToken.None, out secondStatus).duplicate &&
                executor.Execute(request, CancellationToken.None, out secondStatus).errorCode == "IDEMPOTENCY_KEY_CONFLICT",
                "original semantics replay and changed semantics conflict");
        }
    }

    private static void TestAcceptShutdownWindow()
    {
        using (var entered = new ManualResetEventSlim())
        using (var resume = new ManualResetEventSlim())
        {
            Thread old = null;
            var server = new LocalHttpServer(new MainThreadDispatcher(), null, null, null, null, null, null, null, null);
            server.BeforeAccept = () => { old = Thread.CurrentThread; entered.Set(); resume.Wait(4000); };
            try
            {
                Assert(server.Start(RandomTestPort()) && entered.Wait(2000), "listener paused before GetContext");
                int port = server.BoundPort;
                server.Stop();
                Assert(!server.IsRunning && old.IsAlive, "bounded stop with an accept still unwinding");
                server.BeforeAccept = null;
                Assert(server.Start(port), "new listener generation");
                resume.Set();
                Assert(old.Join(2000) && server.IsRunning, "old loop cannot read the new listener");
            }
            finally { resume.Set(); server.Stop(); }
        }
    }

    private static void TestLogShutdown()
    {
        using (var entered = new ManualResetEventSlim())
        using (var resume = new ManualResetEventSlim())
        {
            int writes = 0;
            Action<string> writer = line => { writes++; throw new ObjectDisposedException("writer"); };
            var background = Task.Run(() => Plugin.LogSafely("error", line =>
            {
                entered.Set();
                resume.Wait(3000);
                throw new InvalidOperationException("Unity logging failed");
            }, writer));
            Assert(entered.Wait(2000), "log captured writer");
            writer = null;
            resume.Set();
            Assert(background.Wait(2000) && writes == 1, "both sinks isolated across shutdown");
        }
    }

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
        int port = RandomTestPort();
        grant.Bind(port);
        var active = new ActiveSaveSlotDto { slotName = "Save3", index = 2 };
        string file = Path.Combine(dir, "control-" + port + ".key");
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
            Assert((string)record["sessionId"] == "session-a" && (int)record["httpPort"] == port &&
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
        int port = RandomTestPort();
        string file = Path.Combine(dir, "control-" + port + ".key");
        var slot = new ActiveSaveSlotDto { slotName = "Save1", index = 0 };
        try
        {
            first.Bind(port);
            first.Grant(slot);
            string old = (string)JObject.Parse(File.ReadAllText(file))["token"];
            next.Bind(port);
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

    private static LocalHttpServer GrantTestServer(MainThreadDispatcher disp, ActiveSaveSlotDto slot, string dir, string session,
        Action<CommandExecutor> created = null, Action triggered = null)
    {
        LocalHttpServer server = null;
        var hist = new CommandHistoryStore(null);
        var exec = new CommandExecutor(disp, null, null, null, hist,
            (ms, fr) => WithTurnModal(MakeSnap(105, "h105", false, "MODAL_SKILL_SELECT_OPEN", new List<int> { 2 }),
                "SelectSkillList", BattleActionGate.SkillModalReason, "opt_3"), null,
            (req, play, ms, fr, trk) => {
                Assert(req.CheckGrant != null && req.CheckGrant(), "main thread grant");
                if (triggered != null) triggered();
                trk.SetStage(ExecutionStage.Triggered);
                return CommandExecutor.TriggerOutcome.Success(MakeSnap(100, "h100", true, "READY", new List<int> { 1, 2 }));
            }, 1000, 15, scriptedProgressOverride: BoundUse);
        if (created != null) created(exec);
        server = new LocalHttpServer(disp, exec, hist, null, () => new HealthDto { httpPort = server.BoundPort }, () => new DecisionSnapshotDto(), null, null,
            msg => Console.WriteLine(msg), () => slot) { Grant = new PlayerGrant(dir, session) };
        return server;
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
            int preferred = RandomTestPort();
            // Use only listeners we actually own, including when the game holds the default port.
            for (int i = 0; i < 2; i++)
            {
                var server = GrantTestServer(disp, slot, dir, "instance-" + i);
                servers.Add(server);
                Assert(server.Start(preferred), "start test listener");
                int port = server.BoundPort;
                Assert(port >= preferred && (i == 0 || port > servers[0].BoundPort), "distinct fallback port");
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
