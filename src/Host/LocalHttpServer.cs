using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace ChronoArkGameBridge
{
    /// <summary>
    /// Localhost-only HTTP server (127.0.0.1) exposing read/write battle endpoints.
    /// Rejects non-local requests, enforces 16KB POST limit, and omits wildcard CORS headers.
    /// </summary>
    internal sealed class LocalHttpServer
    {
        private const int MainThreadReadTimeoutMs = 4000;

        private readonly MainThreadDispatcher dispatcher;
        private readonly CommandExecutor executor;
        private readonly BridgeEventLog eventLog;
        private readonly Func<HealthDto> getHealthOnMainThread;
        private readonly Func<DecisionSnapshotDto> getDecisionSnapshotOnMainThread;
        private readonly Func<WorldSnapshotDto> getWorldSnapshotOnMainThread;
        private readonly Func<System.Collections.Specialized.NameValueCollection, object> inspectTooltip;
        private readonly Action<string> log;
        private readonly Func<ActiveSaveSlotDto> readSlot;
        private readonly Encoding utf8NoBom = new UTF8Encoding(false);

        private HttpListener listener;
        private Thread acceptThread;
        private CancellationTokenSource cts;
        private int boundPort;
        internal PlayerGrant Grant;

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
            this.log = log;
            this.readSlot = readSlot ?? WorldStateReader.ReadActiveSaveSlot;
        }

        internal int BoundPort { get { return boundPort; } }
        internal bool IsRunning { get { return listener != null && listener.IsListening; } }

        internal bool Start(int preferredPort)
        {
            cts = new CancellationTokenSource();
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
                    listener = candidate;
                    boundPort = port;
                    acceptThread = new Thread(AcceptLoop)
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
                    try { candidate.Close(); } catch (Exception) { }
                    if (offset == BridgeProtocol.MaxPortFallbackAttempts - 1)
                    {
                        log("HTTP 服务启动失败: " + ex.GetType().Name + ": " + ex.Message);
                    }
                }
            }
            return false;
        }

        internal void Stop()
        {
            try
            {
                if (cts != null) cts.Cancel();
            }
            catch (Exception) { }

            if (Grant != null) Grant.Revoke();
            HttpListener current = listener;
            listener = null;
            if (current != null)
            {
                try { current.Stop(); } catch (Exception) { }
                try { current.Close(); } catch (Exception) { }
            }
        }

        private void AcceptLoop()
        {
            while (listener != null && listener.IsListening && !cts.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = listener.GetContext();
                }
                catch (HttpListenerException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    log("HTTP Accept 异常: " + ex.Message);
                    continue;
                }

                ThreadPool.QueueUserWorkItem(_ => HandleContext(context));
            }
        }

        private void HandleContext(HttpListenerContext context)
        {
            try
            {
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

                string path = (req.Url != null ? req.Url.AbsolutePath : "/").TrimEnd('/');
                if (string.IsNullOrEmpty(path)) path = "/";
                string method = req.HttpMethod != null ? req.HttpMethod.ToUpperInvariant() : "GET";

                if (method == "GET" && (path == "/health" || path == "/"))
                {
                    HealthDto health = dispatcher.Invoke(getHealthOnMainThread, MainThreadReadTimeoutMs, cts.Token);
                    WriteJson(context.Response, 200, health);
                    return;
                }

                if (method == "GET" && path == "/decision-snapshot")
                {
                    DecisionSnapshotDto snap = dispatcher.Invoke(getDecisionSnapshotOnMainThread, MainThreadReadTimeoutMs, cts.Token);
                    WriteJson(context.Response, 200, snap);
                    return;
                }

                if (method == "GET" && path == "/actions/available")
                {
                    DecisionSnapshotDto snap = dispatcher.Invoke(getDecisionSnapshotOnMainThread, MainThreadReadTimeoutMs, cts.Token);
                    WriteJson(context.Response, 200, snap.availableActions);
                    return;
                }

                if (method == "GET" && path == "/world-snapshot")
                {
                    WorldSnapshotDto world = dispatcher.Invoke(getWorldSnapshotOnMainThread, MainThreadReadTimeoutMs, cts.Token);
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

                string key = req.Headers["X-GameBridge-Control"];
                bool passive = path == "/inspect-tooltip" && req.QueryString["view"] != "native";
                if (method == "POST" && !passive && (Grant == null || !Grant.Accepts(key) || req.Headers["Origin"] != null))
                {
                    WriteJson(context.Response, 403, new ErrorResponseDto {
                        errorCode = "PLAYER_GRANT_REQUIRED", message = "Load a save, press F8 and confirm with F9 in game.", retryable = false });
                    return;
                }

                if (method == "POST" && path == "/inspect-tooltip")
                {
                    var query = req.QueryString;
                    object result = dispatcher.Invoke(() => passive || Grant.Allows(key, readSlot())
                        ? inspectTooltip(query) : new ErrorResponseDto { errorCode = "PLAYER_GRANT_REQUIRED" }, MainThreadReadTimeoutMs, cts.Token);
                    WriteJson(context.Response, result is ErrorResponseDto ? 409 : 200, result);
                    return;
                }

                if (method == "POST" && path == "/action")
                {
                    string body;
                    int readErrorCode;
                    string readErrorName;
                    string readErrorMsg;
                    if (!TryReadBoundedBody(req, out body, out readErrorCode, out readErrorName, out readErrorMsg))
                    {
                        WriteJson(context.Response, readErrorCode, new ErrorResponseDto
                        {
                            errorCode = readErrorName,
                            message = readErrorMsg,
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
                        command.CheckGrant = () => Grant.Allows(key, readSlot());
                    int statusCode;
                    CommandResultDto result = executor.Execute(command, cts.Token, out statusCode);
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
                WriteJsonSafe(context.Response, 500, new ErrorResponseDto
                {
                    errorCode = "INTERNAL_ERROR",
                    message = ex.GetType().Name + ": " + ex.Message,
                    retryable = false
                });
            }
            finally
            {
                try { context.Response.Close(); } catch (Exception) { }
            }
        }

        private bool TryReadBoundedBody(
            HttpListenerRequest req,
            out string body,
            out int statusCode,
            out string errorCode,
            out string message)
        {
            body = null;
            statusCode = 200;
            errorCode = null;
            message = null;

            if (req.ContentLength64 > BridgeProtocol.MaxRequestBodyBytes)
            {
                statusCode = 413;
                errorCode = "PAYLOAD_TOO_LARGE";
                message = "Request body exceeds " + BridgeProtocol.MaxRequestBodyBytes + " bytes.";
                return false;
            }

            using (var ms = new MemoryStream())
            {
                byte[] buffer = new byte[4096];
                int total = 0;
                int read;
                while ((read = req.InputStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > BridgeProtocol.MaxRequestBodyBytes)
                    {
                        statusCode = 413;
                        errorCode = "PAYLOAD_TOO_LARGE";
                        message = "Request body exceeds " + BridgeProtocol.MaxRequestBodyBytes + " bytes.";
                        return false;
                    }
                    ms.Write(buffer, 0, read);
                }
                body = utf8NoBom.GetString(ms.ToArray());
                return true;
            }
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
