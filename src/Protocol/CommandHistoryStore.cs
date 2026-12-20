using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ChronoArkGameBridge
{
    internal enum HistoryLookupStatus
    {
        NotFound = 0,
        Found = 1,
        Evicted = 2,
        ReadFault = 3
    }

    /// <summary>
    /// Thread-safe bounded idempotency store mapping commandId -> deep-cloned CommandResultDto,
    /// plus a session-wide lightweight seenCommandIds set so evicted IDs can NEVER be replayed,
    /// plus best-effort JSONL audit trail in commands.jsonl.
    /// </summary>
    internal sealed class CommandHistoryStore
    {
        internal const int DefaultMaxEntries = 200;

        private readonly object gate = new object();
        private readonly int maxEntries;
        private readonly Dictionary<string, CommandResultDto> byId =
            new Dictionary<string, CommandResultDto>(StringComparer.Ordinal);
        private readonly Queue<string> order = new Queue<string>();
        // D-01: Bound each new key, never evict the session's replay protection.
        private readonly HashSet<string> seenCommandIds =
            new HashSet<string>(StringComparer.Ordinal);
        private readonly string commandsLogPath;
        private readonly Encoding utf8NoBom = new UTF8Encoding(false);
        private long diskWriteFailureCount;
        private string lastDiskWriteError;

        internal long DiskWriteFailureCount { get { lock (gate) return diskWriteFailureCount; } }
        internal string LastDiskWriteError { get { lock (gate) return lastDiskWriteError; } }

        // Optional test seams for deterministic fault injection (null in production).
        internal Func<CommandResultDto, CommandResultDto> CloneOverride { get; set; }
        internal Action<string, bool> BeforeMemoryUpsertHook { get; set; }
        internal Action<string> BeforeMinimalFallbackHook { get; set; }
        internal Action<CommandResultDto> DiskPersistOverride { get; set; }

        internal CommandHistoryStore(string directory)
            : this(directory, DefaultMaxEntries)
        {
        }

        internal CommandHistoryStore(string directory, int maxEntries)
        {
            this.maxEntries = maxEntries > 0 ? maxEntries : DefaultMaxEntries;
            commandsLogPath = string.IsNullOrEmpty(directory)
                ? null
                : Path.Combine(directory, "commands.jsonl");
        }

        /// <summary>
        /// Distinguishes Found vs NotFound vs Evicted (D-01) vs ReadFault (D-02) so callers
        /// fail closed instead of treating clone/read errors or evicted IDs as unseen commands.
        /// </summary>
        internal HistoryLookupStatus TryGetDetailed(
            string commandId,
            out CommandResultDto result,
            out Exception readError)
        {
            result = null;
            readError = null;
            if (string.IsNullOrEmpty(commandId)) return HistoryLookupStatus.NotFound;

            lock (gate)
            {
                CommandResultDto stored;
                if (byId.TryGetValue(commandId, out stored) && stored != null)
                {
                    try
                    {
                        result = CloneResult(stored);
                        return HistoryLookupStatus.Found;
                    }
                    catch (Exception ex)
                    {
                        readError = ex;
                        return HistoryLookupStatus.ReadFault;
                    }
                }

                if (seenCommandIds.Contains(commandId))
                {
                    return HistoryLookupStatus.Evicted;
                }

                return HistoryLookupStatus.NotFound;
            }
        }

        internal bool TryGet(string commandId, out CommandResultDto result)
        {
            Exception ignored;
            return TryGetDetailed(commandId, out result, out ignored) == HistoryLookupStatus.Found;
        }

        /// <summary>
        /// Writes a deep-cloned copy into the in-memory idempotency map.
        /// Throws if cloning or in-memory registration fails so callers can enforce idempotency safety.
        /// Disk audit persistence is strictly best-effort and never throws out of Upsert.
        /// </summary>
        internal void Upsert(CommandResultDto result, bool persistToDisk)
        {
            if (result == null || string.IsNullOrEmpty(result.commandId))
            {
                throw new ArgumentException("CommandResultDto and commandId must be non-empty.");
            }

            if (BeforeMemoryUpsertHook != null)
            {
                BeforeMemoryUpsertHook(result.commandId, persistToDisk);
            }

            CommandResultDto storedCopy = CloneResult(result);
            StoreInMemoryUnderLock(storedCopy);

            if (persistToDisk)
            {
                TryPersistToDiskBestEffort(storedCopy);
            }
        }

        /// <summary>
        /// Minimal shallow-safe fallback used only when normal Upsert (e.g. deep snapshot clone)
        /// fails on a terminal transition. Preserves ok/status/errorCode consistency (D-03) while
        /// dropping mutable nested snapshot/verification so a terminal idempotency record is stored.
        /// </summary>
        internal void UpsertMinimalFallback(
            string commandId,
            string commandType,
            string status,
            bool ok,
            string errorCode,
            string stage,
            long receivedAt,
            long completedAt,
            string message,
            string requestFingerprint = null)
        {
            if (string.IsNullOrEmpty(commandId)) return;

            if (BeforeMinimalFallbackHook != null)
            {
                BeforeMinimalFallbackHook(commandId);
            }

            var minimal = new CommandResultDto
            {
                protocolVersion = BridgeProtocol.ProtocolVersion,
                commandId = commandId,
                commandType = commandType,
                requestFingerprint = requestFingerprint,
                status = status,
                ok = ok,
                duplicate = false,
                errorCode = errorCode,
                executionStage = stage,
                message = message,
                retryable = false,
                retryRequiresNewCommandId = false,
                receivedAt = receivedAt,
                completedAt = completedAt,
                verification = null,
                snapshot = null
            };

            StoreInMemoryUnderLock(minimal);
            TryPersistToDiskBestEffort(minimal);
        }

        private CommandResultDto CloneResult(CommandResultDto source)
        {
            if (CloneOverride != null)
            {
                return CloneOverride(source);
            }
            return source.Clone();
        }

        private void StoreInMemoryUnderLock(CommandResultDto storedCopy)
        {
            // Both regular writes and minimal fallbacks enter the session set here.
            if (!BridgeProtocol.IsValidNewCommandId(storedCopy.commandId))
                throw new ArgumentException("Invalid commandId for history registration.");

            lock (gate)
            {
                seenCommandIds.Add(storedCopy.commandId);
                if (!byId.ContainsKey(storedCopy.commandId))
                {
                    order.Enqueue(storedCopy.commandId);
                    while (order.Count > maxEntries)
                    {
                        string evicted = order.Dequeue();
                        byId.Remove(evicted);
                    }
                }
                byId[storedCopy.commandId] = storedCopy;
            }
        }

        private void TryPersistToDiskBestEffort(CommandResultDto result)
        {
            try
            {
                if (DiskPersistOverride != null)
                {
                    DiskPersistOverride(result);
                    return;
                }
                if (string.IsNullOrEmpty(commandsLogPath)) return;
                AppendJsonLine(result);
            }
            catch (Exception ex)
            {
                // Keep a bounded diagnostic without retaining exceptions or filesystem paths.
                string summary = ex.GetType().Name + " (0x" + ex.HResult.ToString("X8") + ")";
                lock (gate)
                {
                    diskWriteFailureCount++;
                    lastDiskWriteError = summary;
                }
            }
        }

        private void AppendJsonLine(CommandResultDto result)
        {
            string dir = Path.GetDirectoryName(commandsLogPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var auditRecord = new
            {
                result.commandId,
                result.commandType,
                result.status,
                result.ok,
                result.errorCode,
                result.errorType,
                result.errorMessage,
                result.executionStage,
                result.lastObservedSequence,
                result.modalType,
                result.message,
                result.retryable,
                result.retryRequiresNewCommandId,
                result.receivedAt,
                result.completedAt,
                result.verification
            };
            string line = StateSerializer.SerializeObject(auditRecord, indented: false) + Environment.NewLine;
            File.AppendAllText(commandsLogPath, line, utf8NoBom);
        }
    }
}
