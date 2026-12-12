using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ChronoArkGameBridge
{
    internal enum DispatchResultKind
    {
        Completed = 0,
        CancelledBeforeStart = 1,
        TimedOutWhileRunning = 2,
        Faulted = 3,
        ShuttingDown = 4
    }

    internal sealed class DispatchOutcome<T>
    {
        internal DispatchResultKind Kind;
        internal T Value;
        internal Exception Exception;
    }

    /// <summary>
    /// Marshals work from background HTTP threads onto the Unity main thread
    /// with atomic accept+enqueue under queueGate and atomic QUEUED -> RUNNING -> COMPLETED /
    /// QUEUED -> CANCELLED transitions so timed-out or shutdown-cancelled callbacks never
    /// silently run or get orphaned after StopAccepting().
    /// </summary>
    internal sealed class MainThreadDispatcher
    {
        private const int MaxActionsPerFrame = 16;

        private const int StateQueued = 0;
        private const int StateRunning = 1;
        private const int StateCompleted = 2;
        private const int StateCancelled = 3;

        private sealed class WorkItem
        {
            internal Action Execute;
            internal Action CancelOnShutdown;
        }

        private readonly object queueGate = new object();
        private readonly Queue<WorkItem> queue = new Queue<WorkItem>();
        private volatile bool accepting = true;
        private volatile int stopGeneration;

        internal bool IsAccepting { get { return accepting; } }

        internal int PendingCount
        {
            get
            {
                lock (queueGate)
                {
                    return queue.Count;
                }
            }
        }

        /// <summary>
        /// Atomically stops accepting new work, drains any queued items, and cancels them
        /// immediately so callers wake up with a deterministic terminal state and zero orphans remain.
        /// </summary>
        internal void StopAccepting()
        {
            List<WorkItem> drained = null;
            lock (queueGate)
            {
                if (!accepting)
                {
                    return;
                }
                accepting = false;
                stopGeneration++;
                if (queue.Count > 0)
                {
                    drained = new List<WorkItem>(queue);
                    queue.Clear();
                }
            }

            if (drained != null)
            {
                for (int i = 0; i < drained.Count; i++)
                {
                    try
                    {
                        drained[i].CancelOnShutdown();
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }

        internal void ResumeAccepting()
        {
            lock (queueGate) accepting = true;
        }

        internal void Drain()
        {
            List<WorkItem> batch = null;
            int generation;
            lock (queueGate)
            {
                generation = stopGeneration;
                int count = Math.Min(MaxActionsPerFrame, queue.Count);
                if (count == 0)
                {
                    return;
                }
                batch = new List<WorkItem>(count);
                for (int i = 0; i < count; i++)
                {
                    batch.Add(queue.Dequeue());
                }
            }

            for (int i = 0; i < batch.Count; i++)
            {
                try
                {
                    if (accepting && generation == stopGeneration) batch[i].Execute();
                    else batch[i].CancelOnShutdown();
                }
                catch (Exception)
                {
                    // Individual work items capture exceptions into their TaskCompletionSource.
                }
            }
        }

        internal T Invoke<T>(Func<T> func, int timeoutMs, CancellationToken cancellationToken)
        {
            DispatchOutcome<T> outcome = InvokeCancellable(func, timeoutMs, cancellationToken, null);
            if (outcome.Kind == DispatchResultKind.Completed)
            {
                return outcome.Value;
            }
            if (outcome.Kind == DispatchResultKind.ShuttingDown || cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException("MainThreadDispatcher is shutting down.", cancellationToken);
            }
            if (outcome.Kind == DispatchResultKind.Faulted && outcome.Exception != null)
            {
                throw outcome.Exception;
            }
            throw new TimeoutException("Timed out waiting for Unity main thread execution (" + outcome.Kind + ").");
        }

        /// <summary>
        /// Dispatches work to the main thread with atomic accept+enqueue and atomic cancellation proof.
        /// If timeout occurs while the callback is already RUNNING, <paramref name="onLateCompletion"/>
        /// is guaranteed to be invoked once the main-thread callback finishes (without blocking the main thread).
        /// </summary>
        internal DispatchOutcome<T> InvokeCancellable<T>(
            Func<T> func,
            int timeoutMs,
            CancellationToken cancellationToken,
            Action onLateCompletion,
            int completionTimeoutMs = 0)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new DispatchOutcome<T>
                {
                    Kind = DispatchResultKind.ShuttingDown,
                    Exception = new OperationCanceledException(cancellationToken)
                };
            }

            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            int state = StateQueued;
            int lateCleanupRegistered = 0;
            int lateCleanupFired = 0;

            Action fireLateCleanupOnce = () =>
            {
                if (onLateCompletion != null && Interlocked.Exchange(ref lateCleanupFired, 1) == 0)
                {
                    try { onLateCompletion(); } catch (Exception) { }
                }
            };

            var item = new WorkItem
            {
                CancelOnShutdown = () =>
                {
                    if (Interlocked.CompareExchange(ref state, StateCancelled, StateQueued) == StateQueued)
                    {
                        tcs.TrySetCanceled();
                    }
                },
                Execute = () =>
                {
                    if (cancellationToken.IsCancellationRequested || !accepting)
                    {
                        if (Interlocked.CompareExchange(ref state, StateCancelled, StateQueued) == StateQueued)
                        {
                            tcs.TrySetCanceled();
                            return;
                        }
                    }

                    // Atomically claim QUEUED -> RUNNING. If already CANCELLED, skip without executing func.
                    if (Interlocked.CompareExchange(ref state, StateRunning, StateQueued) != StateQueued)
                    {
                        return;
                    }

                    try
                    {
                        T result = func();
                        tcs.TrySetResult(result);
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                    }
                    finally
                    {
                        Interlocked.Exchange(ref state, StateCompleted);
                        if (Volatile.Read(ref lateCleanupRegistered) == 1)
                        {
                            fireLateCleanupOnce();
                        }
                    }
                }
            };

            Stopwatch completionTimer = completionTimeoutMs > timeoutMs ? Stopwatch.StartNew() : null;
            // A2-06: Atomic accepting check + enqueue so StopAccepting() can never leave an orphan in queue.
            lock (queueGate)
            {
                if (!accepting)
                {
                    return new DispatchOutcome<T>
                    {
                        Kind = DispatchResultKind.ShuttingDown,
                        Exception = new OperationCanceledException("MainThreadDispatcher is shutting down.")
                    };
                }
                queue.Enqueue(item);
            }

            bool finishedInTime;
            try
            {
                finishedInTime = tcs.Task.Wait(timeoutMs, cancellationToken);
                if (!finishedInTime)
                {
                    // A queued callback can still be cancelled. Once it starts, wait for that
                    // same callback within the caller's deadline without enqueueing another.
                    if (Interlocked.CompareExchange(ref state, StateCancelled, StateQueued) == StateQueued)
                        return new DispatchOutcome<T> { Kind = DispatchResultKind.CancelledBeforeStart };

                    long remaining = completionTimer != null ? completionTimeoutMs - completionTimer.ElapsedMilliseconds : 0;
                    if (remaining > 0)
                        finishedInTime = tcs.Task.Wait((int)remaining, cancellationToken);
                }
            }
            catch (AggregateException agg)
            {
                Exception inner = agg.InnerException ?? agg;
                if (tcs.Task.IsCanceled)
                {
                    return new DispatchOutcome<T>
                    {
                        Kind = !accepting || cancellationToken.IsCancellationRequested
                            ? DispatchResultKind.ShuttingDown
                            : DispatchResultKind.CancelledBeforeStart,
                        Exception = inner
                    };
                }
                return new DispatchOutcome<T>
                {
                    Kind = DispatchResultKind.Faulted,
                    Exception = inner
                };
            }
            catch (OperationCanceledException ex)
            {
                // Try to cancel before start; if already running, hand off cleanup.
                if (Interlocked.CompareExchange(ref state, StateCancelled, StateQueued) == StateQueued)
                {
                    return new DispatchOutcome<T>
                    {
                        Kind = DispatchResultKind.ShuttingDown,
                        Exception = ex
                    };
                }
                Interlocked.Exchange(ref lateCleanupRegistered, 1);
                if (Volatile.Read(ref state) == StateCompleted)
                {
                    fireLateCleanupOnce();
                }
                return new DispatchOutcome<T>
                {
                    Kind = DispatchResultKind.TimedOutWhileRunning,
                    Exception = ex
                };
            }

            if (finishedInTime)
            {
                if (tcs.Task.IsFaulted)
                {
                    Exception inner = tcs.Task.Exception != null && tcs.Task.Exception.InnerException != null
                        ? tcs.Task.Exception.InnerException
                        : (Exception)tcs.Task.Exception;
                    return new DispatchOutcome<T> { Kind = DispatchResultKind.Faulted, Exception = inner };
                }
                if (tcs.Task.IsCanceled)
                {
                    return new DispatchOutcome<T>
                    {
                        Kind = !accepting || cancellationToken.IsCancellationRequested
                            ? DispatchResultKind.ShuttingDown
                            : DispatchResultKind.CancelledBeforeStart
                    };
                }
                return new DispatchOutcome<T> { Kind = DispatchResultKind.Completed, Value = tcs.Task.Result };
            }

            // Callback already transitioned to RUNNING (or just COMPLETED): transfer late cleanup ownership.
            Interlocked.Exchange(ref lateCleanupRegistered, 1);
            if (Volatile.Read(ref state) == StateCompleted)
            {
                fireLateCleanupOnce();
            }

            return new DispatchOutcome<T> { Kind = DispatchResultKind.TimedOutWhileRunning };
        }
    }
}
