using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ChronoArkGameBridge
{
    internal sealed class DispatchQueueFullException : Exception
    {
        internal DispatchQueueFullException() : base("Unity main thread queue is full.") { }
    }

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
        internal const int MaxActionsPerFrame = 16;
        internal const int MaxPendingReads = 16;
        private const int MaxPendingPriority = 24;

        private const int StateQueued = 0;
        private const int StateRunning = 1;
        private const int StateCompleted = 2;
        private const int StateCancelled = 3;

        private sealed class WorkItem
        {
            internal Func<bool> TryExecute;
            internal Action CancelOnShutdown;
            internal long Sequence;
        }

        private readonly object queueGate = new object();
        private readonly LinkedList<WorkItem> reads = new LinkedList<WorkItem>();
        private readonly LinkedList<WorkItem> priority = new LinkedList<WorkItem>();
        private long nextSequence;
        private volatile bool accepting = true;
        private volatile int stopGeneration;

        // Test seam for the interval between the shutdown CAS and publication to waiters.
        internal Action AfterShutdownCancellation { get; set; }

        internal bool IsAccepting { get { return accepting; } }

        internal int PendingCount
        {
            get
            {
                lock (queueGate)
                {
                    return reads.Count + priority.Count;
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
                if (reads.Count + priority.Count > 0)
                {
                    drained = new List<WorkItem>(priority);
                    drained.AddRange(reads);
                    priority.Clear();
                    reads.Clear();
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
            // Freeze the frame boundary, but leave unclaimed work visible to StopAccepting.
            long boundary;
            lock (queueGate)
            {
                if (reads.Count + priority.Count == 0) return;
                boundary = nextSequence;
            }

            int executed = 0;
            while (executed < MaxActionsPerFrame)
            {
                WorkItem item;
                int generation;
                lock (queueGate)
                {
                    var queue = priority.First != null && priority.First.Value.Sequence <= boundary
                        ? priority : reads;
                    if (queue.First == null || queue.First.Value.Sequence > boundary) return;
                    generation = stopGeneration;
                    item = queue.First.Value;
                    queue.RemoveFirst();
                }
                try
                {
                    if (!accepting || generation != stopGeneration) item.CancelOnShutdown();
                    else if (item.TryExecute()) executed++;
                }
                catch (Exception)
                {
                    // Individual work items capture exceptions into their TaskCompletionSource.
                }
            }
        }

        internal T Invoke<T>(Func<T> func, int timeoutMs, CancellationToken cancellationToken, bool highPriority = false)
        {
            DispatchOutcome<T> outcome = InvokeCancellable(func, timeoutMs, cancellationToken, null, highPriority: highPriority);
            if (outcome.Kind == DispatchResultKind.Completed)
            {
                return outcome.Value;
            }
            if (outcome.Kind == DispatchResultKind.ShuttingDown || cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException("MainThreadDispatcher is shutting down.", cancellationToken);
            }
            if (outcome.Exception is DispatchQueueFullException ||
                (outcome.Kind == DispatchResultKind.Faulted && outcome.Exception != null))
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
            int completionTimeoutMs = 0,
            bool highPriority = true)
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
                        try
                        {
                            var afterCancel = AfterShutdownCancellation;
                            if (afterCancel != null) afterCancel();
                        }
                        finally { tcs.TrySetCanceled(); }
                    }
                },
                TryExecute = () =>
                {
                    if (cancellationToken.IsCancellationRequested || !accepting)
                    {
                        if (Interlocked.CompareExchange(ref state, StateCancelled, StateQueued) == StateQueued)
                        {
                            tcs.TrySetCanceled();
                            return false;
                        }
                    }

                    // Atomically claim QUEUED -> RUNNING. If already CANCELLED, skip without executing func.
                    if (Interlocked.CompareExchange(ref state, StateRunning, StateQueued) != StateQueued)
                    {
                        return false;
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
                    return true;
                }
            };

            Stopwatch completionTimer = completionTimeoutMs > timeoutMs ? Stopwatch.StartNew() : null;
            LinkedListNode<WorkItem> node;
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
                var queue = highPriority ? priority : reads;
                if (queue.Count >= (highPriority ? MaxPendingPriority : MaxPendingReads))
                {
                    // Command callers already handle this outcome as proof of no side effects.
                    return new DispatchOutcome<T> {
                        Kind = DispatchResultKind.CancelledBeforeStart, Exception = new DispatchQueueFullException()
                    };
                }
                item.Sequence = ++nextSequence;
                node = queue.AddLast(item);
            }

            bool finishedInTime;
            try
            {
                finishedInTime = tcs.Task.Wait(timeoutMs, cancellationToken);
                if (!finishedInTime)
                {
                    // A queued callback can still be cancelled. Once it starts, wait for that
                    // same callback within the caller's deadline without enqueueing another.
                    int prior = Interlocked.CompareExchange(ref state, StateCancelled, StateQueued);
                    if (prior == StateQueued) UnlinkCancelled(node);
                    if (prior != StateRunning && prior != StateCompleted)
                        return new DispatchOutcome<T> { Kind = prior == StateCancelled
                            ? DispatchResultKind.ShuttingDown : DispatchResultKind.CancelledBeforeStart };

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
                // A shutdown cancellation may have won the CAS without signaling the task yet.
                int prior = Interlocked.CompareExchange(ref state, StateCancelled, StateQueued);
                if (prior == StateQueued) UnlinkCancelled(node);
                if (prior != StateRunning && prior != StateCompleted)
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

        private void UnlinkCancelled(LinkedListNode<WorkItem> node)
        {
            lock (queueGate)
            {
                if (node.List != null) node.List.Remove(node);
            }
        }
    }
}
