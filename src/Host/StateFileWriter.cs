using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace ChronoArkGameBridge
{
    /// <summary>
    /// Background worker that serializes snapshots and atomically writes state.json,
    /// plus appends diagnostic messages to logs.txt without blocking the Unity main thread.
    /// </summary>
    internal sealed class StateFileWriter
    {
        private const int MaxReplaceAttempts = 3;
        private const int RetryDelayMs = 15;
        private const int MaxQueuedLogs = 256;

        private readonly object gate = new object();
        private readonly string directory;
        private readonly string statePath;
        private readonly string logPath;
        private readonly Thread worker;
        private readonly Queue<string> pendingLogs = new Queue<string>();

        private GameStateSnapshot pendingSnapshot;
        private bool stopping;
        private string notice;
        private DateTime nextNoticeUtc;
        private bool lastWriteFailed;
        private bool firstWriteLogged;

        internal StateFileWriter(string directory)
        {
            this.directory = directory;
            statePath = Path.Combine(directory, "state.json");
            logPath = Path.Combine(directory, "logs.txt");
            worker = new Thread(Run)
            {
                IsBackground = true,
                Name = "ChronoArkGameBridge.StateFileWriter"
            };
            worker.Start();
        }

        internal string StateFilePath { get { return statePath; } }
        internal string LogFilePath { get { return logPath; } }

        internal void Submit(GameStateSnapshot snapshot, bool final)
        {
            lock (gate)
            {
                if (stopping) return;
                pendingSnapshot = snapshot;
                stopping = final;
                Monitor.Pulse(gate);
            }
        }

        internal void EnqueueLog(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message;
            lock (gate)
            {
                if (pendingLogs.Count >= MaxQueuedLogs)
                {
                    pendingLogs.Dequeue();
                }
                pendingLogs.Enqueue(line);
                Monitor.Pulse(gate);
            }
        }

        internal string TakeNotice()
        {
            lock (gate)
            {
                string value = notice;
                notice = null;
                return value;
            }
        }

        internal bool WaitForExit(int milliseconds)
        {
            return worker.Join(milliseconds);
        }

        private void Run()
        {
            string tempPath = statePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var utf8NoBom = new UTF8Encoding(false);

            while (true)
            {
                GameStateSnapshot snapshot;
                bool final;
                List<string> logsBatch = null;

                lock (gate)
                {
                    while (pendingSnapshot == null && pendingLogs.Count == 0 && !stopping)
                    {
                        Monitor.Wait(gate);
                    }

                    snapshot = pendingSnapshot;
                    pendingSnapshot = null;
                    final = stopping;

                    if (pendingLogs.Count > 0)
                    {
                        logsBatch = new List<string>(pendingLogs.Count);
                        while (pendingLogs.Count > 0)
                        {
                            logsBatch.Add(pendingLogs.Dequeue());
                        }
                    }
                }

                if (snapshot != null)
                {
                    WriteSnapshotAtomically(snapshot, tempPath, utf8NoBom);
                }

                if (logsBatch != null)
                {
                    AppendLogs(logsBatch, utf8NoBom);
                }

                if (final)
                {
                    break;
                }
            }

            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void WriteSnapshotAtomically(GameStateSnapshot snapshot, string tempPath, Encoding encoding)
        {
            try
            {
                Directory.CreateDirectory(directory);
                string json = StateSerializer.Serialize(snapshot);
                File.WriteAllText(tempPath, json, encoding);

                Exception lastEx = null;
                for (int attempt = 1; attempt <= MaxReplaceAttempts; attempt++)
                {
                    try
                    {
                        if (File.Exists(statePath))
                        {
                            File.Replace(tempPath, statePath, null);
                        }
                        else
                        {
                            File.Move(tempPath, statePath);
                        }
                        lastEx = null;
                        break;
                    }
                    catch (IOException ex)
                    {
                        lastEx = ex;
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        lastEx = ex;
                    }

                    if (attempt < MaxReplaceAttempts)
                    {
                        Thread.Sleep(RetryDelayMs * attempt);
                    }
                }

                if (lastEx != null)
                {
                    throw lastEx;
                }

                Report(false, "JSON 写入成功 sequence=" + snapshot.sequence + " status=" + snapshot.status);
            }
            catch (Exception ex)
            {
                Report(true, "JSON 写入异常 " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void AppendLogs(List<string> lines, Encoding encoding)
        {
            try
            {
                Directory.CreateDirectory(directory);
                File.AppendAllLines(logPath, lines, encoding);
            }
            catch (Exception)
            {
                // Never disrupt gameplay if log file is locked or unavailable.
            }
        }

        private void Report(bool error, string message)
        {
            DateTime now = DateTime.UtcNow;
            bool shouldEmit = !firstWriteLogged || lastWriteFailed != error || now >= nextNoticeUtc;
            if (!shouldEmit) return;

            firstWriteLogged = true;
            lastWriteFailed = error;
            nextNoticeUtc = now.AddSeconds(30);

            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message;
            lock (gate)
            {
                notice = message;
                if (pendingLogs.Count < MaxQueuedLogs)
                {
                    pendingLogs.Enqueue(line);
                }
            }
        }
    }
}
