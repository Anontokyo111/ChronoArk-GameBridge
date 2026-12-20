using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ChronoArkGameBridge
{
    /// <summary>
    /// Localhost-only HTTP server (127.0.0.1) exposing read/write battle endpoints.
    /// Rejects non-local requests, enforces 16KB POST limit, and omits wildcard CORS headers.
    /// </summary>
    internal sealed class LocalHttpServer
    {
        private static ErrorResponseDto InternalError()
        {
            return new ErrorResponseDto
            {
                errorCode = "INTERNAL_ERROR",
                message = "The server could not complete the request.",
                retryable = false
            };
        }

        private const int MainThreadReadTimeoutMs = 4000;
        private const int BodyReadTimeoutMs = 3000;
        internal const int MaxConcurrentReads = 8;
        internal const int MaxConcurrentActions = 2;

        private readonly MainThreadDispatcher dispatcher;
        private readonly CommandExecutor executor;
        private readonly BridgeEventLog eventLog;
        private readonly Func<HealthDto> getHealthOnMainThread;
        private readonly Func<DecisionSnapshotDto> getDecisionSnapshotOnMainThread;
        private readonly Func<WorldSnapshotDto> getWorldSnapshotOnMainThread;
        private readonly Func<System.Collections.Specialized.NameValueCollection, object> inspectTooltip;
        private readonly Action<string> log;
        private readonly Func<ActiveSaveSlotDto> readSlot;
        private static readonly Encoding utf8NoBom = new UTF8Encoding(false);

        private volatile HttpListener listener;
        private Thread acceptThread;
        private CancellationTokenSource cts;
        private int boundPort;
        internal PlayerGrant Grant;
        internal Action BeforeAccept { get; set; }

        internal LocalHttpServer(
            MainThreadDispatcher dispatcher,
            CommandExecutor executor,
            CommandHistoryStore history,
            BridgeEventLog eventLog,
            Func<HealthDto> getHealthOnMainThread,
            Func<DecisionSnapshotDto> getDecisionSnapshotOnMainThread,
            Func<WorldSnapshotDto> getWorldSnapshotOnMainThread,
            Func<System.Collections.Specialized.NameValueCollection, object> inspectTooltip,
            Action<string> log, Func<ActiveSaveSlotDto> readSlot = null)
        {
            this.dispatcher = dispatcher;
            this.executor = executor;
            this.eventLog = eventLog;
            this.getHealthOnMainThread = getHealthOnMainThread;
            this.getDecisionSnapshotOnMainThread = getDecisionSnapshotOnMainThread;
            this.getWorldSnapshotOnMainThread = getWorldSnapshotOnMainThread;
            this.inspectTooltip = inspectTooltip;
            this.log = message =>
            {
                try { if (log != null) log(message); }
                catch (Exception) { }
            };
            this.readSlot = readSlot ?? WorldStateReader.ReadActiveSaveSlot;
        }

        internal int BoundPort { get { return boundPort; } }
        internal bool IsRunning
        {
            get
            {
                var current = listener;
                try { return current != null && current.IsListening; }
                catch (ObjectDisposedException) { return false; }
            }
        }

        internal bool Start(int preferredPort)
        {
            if (listener != null) return false;
            var lifetime = new CancellationTokenSource();
            var token = lifetime.Token;
            for (int offset = 0; offset < BridgeProtocol.MaxPortFallbackAttempts; offset++)
            {
                int port = preferredPort + offset;
                var candidate = new HttpListener();
                string prefix = "http://127.0.0.1:" + port + "/";
                try
                {
                    candidate.Prefixes.Add(prefix);
                    candidate.Start();
                    if (Grant != null) Grant.Bind(port);
                    cts = lifetime;
                    listener = candidate;
                    boundPort = port;
                    acceptThread = new Thread(() => AcceptLoop(candidate, token))
                    {
                        IsBackground = true,
                        Name = "ChronoArkGameBridge.HttpServer"
                    };
                    acceptThread.Start();
                    log("HTTP 服务启动成功 " + prefix);
                    return true;
                }
                catch (Exception ex)
                {
                    listener = null;
                    acceptThread = null;
                    cts = null;
                    try { candidate.Close(); } catch (Exception) { }
                    if (offset == BridgeProtocol.MaxPortFallbackAttempts - 1)
                    {
                        log("HTTP 服务启动失败: " + ex.GetType().Name + ": " + ex.Message);
                    }
                }
            }
            lifetime.Dispose();
            return false;
        }

        // Start and Stop run on the host thread. Workers only see their own lifetime.
        internal void Stop()
        {
            var current = listener;
            var thread = acceptThread;
            var lifetime = cts;
            listener = null;
            acceptThread = null;
            cts = null;
            try { if (lifetime != null) lifetime.Cancel(); }
            catch (AggregateException ex) { log("HTTP 停机回调异常: " + ex.Message); }
            if (Grant != null) Grant.Revoke();
            if (current != null)
            {
                try { current.Stop(); } catch (Exception) { }
                try { current.Close(); } catch (Exception) { }
            }
            if (thread != null && thread != Thread.CurrentThread) thread.Join(500);
            // In-flight handlers can still use token.WaitHandle. Leave disposal to GC.
        }

        private sealed class RequestLimits
        {
            private readonly SemaphoreSlim reads = new SemaphoreSlim(MaxConcurrentReads);
            private readonly SemaphoreSlim actions = new SemaphoreSlim(MaxConcurrentActions);
            private readonly SemaphoreSlim health = new SemaphoreSlim(2);
            private readonly SemaphoreSlim results = new SemaphoreSlim(2);

            internal SemaphoreSlim ForRoute(string method, string path)
            {
                if (method == "GET" && (path == "/health" || path == "/")) return health;
                if (method == "GET" && path.StartsWith("/result/", StringComparison.Ordinal)) return results;
                if (method == "POST" && path == "/action") return actions;
                return reads;
            }
        }

        private void AcceptLoop(HttpListener current, CancellationToken token)
        {
            // Old handlers can release only their own listener's slots after a restart.
            var limits = new RequestLimits();
            while (true)
            {
                try
                {
                    if (token.IsCancellationRequested || !current.IsListening) return;
                    var before = BeforeAccept;
                    if (before != null) before();
                    Admit(current.GetContext(), limits, token);
                }
                catch (HttpListenerException) { return; }
                catch (ObjectDisposedException) { return; }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested) return;
                    log("HTTP Accept 异常: " + ex.Message);
                }
            }
        }

        private void Admit(HttpListenerContext context, RequestLimits limits, CancellationToken token)
        {
            try
            {
                var req = context.Request;
                string path = (req.Url != null ? req.Url.AbsolutePath : "/").TrimEnd('/');
                if (string.IsNullOrEmpty(path)) path = "/";
                string method = (req.HttpMethod ?? "GET").ToUpperInvariant();
                var slots = limits.ForRoute(method, path);
                // Bracket the non-blocking acquisition. A pulse even between Wait and
                // the marker read must invalidate this request, before worker scheduling/I/O.
                bool action = method == "POST" && path == "/action";
                long generation = action ? executor.ControlGeneration : 0;
                if (!slots.Wait(0))
                {
                    if (req.HasEntityBody) context.Response.KeepAlive = false;
                    WriteOverload(context.Response, "HTTP request limit reached.");
                    context.Response.Close();
                    return;
                }

                try
                {
                    var admission = action ? new ControlAdmission(generation, executor.HumanControl) : null;
                    Task.Run(() => HandleContext(context, method, path, token, slots, admission));
                }
                catch { slots.Release(); throw; }
            }
            catch (Exception ex)
            {
                // A disconnect while rejecting a request must not stop the listener.
                try { context.Response.Abort(); } catch (Exception) { }
                log("HTTP 准入异常: " + ex.Message);
            }
        }

        private async Task HandleContext(HttpListenerContext context, string method, string path,
            CancellationToken token, SemaphoreSlim slots, ControlAdmission admission)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                HttpListenerRequest req = context.Request;
                if (!req.IsLocal)
                {
                    WriteJson(context.Response, 403, new ErrorResponseDto
                    {
                        errorCode = "LOCAL_ONLY",
                        message = "Only loopback (127.0.0.1) requests are allowed.",
                        retryable = false
                    });
                    return;
                }

                if (method == "GET" && (path == "/health" || path == "/"))
                {
                    HealthDto health = dispatcher.Invoke(getHealthOnMainThread, MainThreadReadTimeoutMs, token, highPriority: true);
                    WriteJson(context.Response, 200, health);
                    return;
                }

                if (method == "GET" && path == "/decision-snapshot")
                {
                    DecisionSnapshotDto snap = dispatcher.Invoke(getDecisionSnapshotOnMainThread, MainThreadReadTimeoutMs, token);
                    WriteJson(context.Response, 200, snap);
                    return;
                }

                if (method == "GET" && path == "/actions/available")
                {
                    DecisionSnapshotDto snap = dispatcher.Invoke(getDecisionSnapshotOnMainThread, MainThreadReadTimeoutMs, token);
                    WriteJson(context.Response, 200, snap.availableActions);
                    return;
                }

                if (method == "GET" && path == "/world-snapshot")
                {
                    WorldSnapshotDto world = dispatcher.Invoke(getWorldSnapshotOnMainThread, MainThreadReadTimeoutMs, token);
                    WriteJson(context.Response, 200, world);
                    return;
                }

                if (method == "GET" && path == "/events")
                {
                    long sinceEventId = ParseQueryLong(req, "sinceEventId");
                    long sinceSeq = ParseQueryLong(req, "sinceSequence");
                    EventFeedDto feed = eventLog != null ? eventLog.GetSince(sinceEventId, sinceSeq) : new EventFeedDto();
                    WriteJson(context.Response, 200, feed);
                    return;
                }

                if (method == "GET" && path.StartsWith("/result/", StringComparison.Ordinal))
                {
                    string commandId = Uri.UnescapeDataString(path.Substring("/result/".Length));
                    CommandResultDto found;
                    int resultStatusCode;
                    ErrorResponseDto resultError;
                    if (executor.TryGetCommandResult(commandId, out found, out resultStatusCode, out resultError))
                    {
                        WriteJson(context.Response, resultStatusCode, found);
                    }
                    else
                    {
                        WriteJson(context.Response, resultStatusCode, resultError);
                    }
                    return;
                }

                var issuer = Grant;
                string key = req.Headers["X-GameBridge-Control"];
                bool passive = path == "/inspect-tooltip" && req.QueryString["view"] != "native";
                if (method == "POST" && !passive && (issuer == null || !issuer.Accepts(key) || req.Headers["Origin"] != null))
                {
                    WriteJson(context.Response, 403, new ErrorResponseDto {
                        errorCode = "PLAYER_GRANT_REQUIRED", message = "Load a save, press F8 and confirm with F9 in game.", retryable = false });
                    return;
                }

                if (method == "POST" && path == "/inspect-tooltip")
                {
                    var query = req.QueryString;
                    object result = dispatcher.Invoke(() => passive || issuer.Allows(key, readSlot())
                        ? inspectTooltip(query) : new ErrorResponseDto { errorCode = "PLAYER_GRANT_REQUIRED" }, MainThreadReadTimeoutMs, token);
                    WriteJson(context.Response, result is ErrorResponseDto ? 409 : 200, result);
                    return;
                }

                if (method == "POST" && path == "/action")
                {
                    string body;
                    try
                    {
                        body = await ReadBoundedBody(req.InputStream, req.ContentLength64, token).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        context.Response.KeepAlive = false;
                        WriteJson(context.Response, 408, new ErrorResponseDto
                        {
                            errorCode = "BODY_READ_TIMEOUT",
                            message = "Request body read deadline exceeded.",
                            retryable = true
                        });
                        return;
                    }
                    if (body == null)
                    {
                        context.Response.KeepAlive = false;
                        WriteJson(context.Response, 413, new ErrorResponseDto
                        {
                            errorCode = "PAYLOAD_TOO_LARGE",
                            message = "Request body exceeds " + BridgeProtocol.MaxRequestBodyBytes + " bytes.",
                            retryable = false
                        });
                        return;
                    }

                    CommandRequest command;
                    try
                    {
                        command = StateSerializer.DeserializeObject<CommandRequest>(body);
                    }
                    catch (Exception ex)
                    {
                        WriteJson(context.Response, 400, new ErrorResponseDto
                        {
                            errorCode = "INVALID_JSON",
                            message = "Failed to parse JSON body: " + ex.Message,
                            retryable = false
                        });
                        return;
                    }

                    if (command != null)
                    {
                        command.Admission = admission;
                        command.CheckGrant = issuer.BindCheck(key, readSlot);
                    }
                    int statusCode;
                    CommandResultDto result = executor.Execute(command, token, out statusCode);
                    WriteJson(context.Response, statusCode, result);
                    return;
                }

                WriteJson(context.Response, 404, new ErrorResponseDto
                {
                    errorCode = "NOT_FOUND",
                    message = "Unknown route: " + method + " " + path,
                    retryable = false
                });
            }
            catch (DispatchQueueFullException ex)
            {
                WriteOverload(context.Response, ex.Message);
            }
            catch (TimeoutException ex)
            {
                WriteJsonSafe(context.Response, 504, new ErrorResponseDto
                {
                    errorCode = "MAIN_THREAD_TIMEOUT",
                    message = ex.Message,
                    retryable = true
                });
            }
            catch (OperationCanceledException)
            {
                WriteJsonSafe(context.Response, 503, new ErrorResponseDto
                {
                    errorCode = "SERVICE_STOPPING",
                    message = "GameBridge HTTP server is shutting down.",
                    retryable = false
                });
            }
            catch (Exception ex)
            {
                log("HTTP 请求处理异常: " + ex.GetType().Name + ": " + ex.Message);
                WriteJsonSafe(context.Response, 500, InternalError());
            }
            finally
            {
                try { context.Response.Close(); } catch (Exception) { }
                slots.Release();
            }
        }

        private void WriteOverload(HttpListenerResponse response, string message)
        {
            WriteJsonSafe(response, 429, new ErrorResponseDto
            {
                errorCode = "SERVER_BUSY", message = message, retryable = true
            });
        }

        // Null denotes an oversized body, including chunked requests without a known length.
        internal static async Task<string> ReadBoundedBody(Stream input, long contentLength, CancellationToken token)
        {
            if (contentLength > BridgeProtocol.MaxRequestBodyBytes) return null;
            var elapsed = Stopwatch.StartNew();
            using (var stop = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (var ms = new MemoryStream())
            {
                byte[] buffer = new byte[4096];
                Task deadline = null;
                try
                {
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        int remaining = BodyReadTimeoutMs - (int)elapsed.ElapsedMilliseconds;
                        if (remaining <= 0) throw new TimeoutException();
                        // HttpListener streams may ignore cancellation once a read starts.
                        // Race the outstanding I/O against one deadline for the whole body.
                        var pending = input.ReadAsync(buffer, 0, buffer.Length, stop.Token);
                        if (!pending.IsCompleted)
                        {
                            if (deadline == null) deadline = Task.Delay(remaining, stop.Token);
                            if (await Task.WhenAny(pending, deadline).ConfigureAwait(false) != pending)
                            {
                                ObserveAbandonedRead(pending);
                                token.ThrowIfCancellationRequested();
                                throw new TimeoutException();
                            }
                        }
                        int read = await pending.ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        if (elapsed.ElapsedMilliseconds >= BodyReadTimeoutMs) throw new TimeoutException();
                        if (read == 0) return utf8NoBom.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                        if (ms.Length + read > BridgeProtocol.MaxRequestBodyBytes) return null;
                        ms.Write(buffer, 0, read);
                    }
                }
                finally { stop.Cancel(); }
            }
        }

        private static void ObserveAbandonedRead(Task pending)
        {
            pending.ContinueWith(t => { var ignored = t.Exception; },
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }

        private void WriteJson(HttpListenerResponse response, int statusCode, object payload)
        {
            string json = StateSerializer.SerializeObject(payload, indented: false);
            byte[] bytes = utf8NoBom.GetBytes(json);
            response.StatusCode = statusCode;
            response.ContentType = "application/json; charset=utf-8";
            response.ContentLength64 = bytes.Length;
            response.OutputStream.Write(bytes, 0, bytes.Length);
        }

        private void WriteJsonSafe(HttpListenerResponse response, int statusCode, object payload)
        {
            try
            {
                WriteJson(response, statusCode, payload);
            }
            catch (Exception)
            {
                // Client disconnected before response could be written.
            }
        }

        private static long ParseQueryLong(HttpListenerRequest req, string key)
        {
            if (req == null || req.QueryString == null) return 0;
            string raw = req.QueryString[key];
            long val;
            return (!string.IsNullOrEmpty(raw) && long.TryParse(raw, out val) && val > 0) ? val : 0;
        }
    }
}
