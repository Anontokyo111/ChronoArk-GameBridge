using System;
using System.Threading;
using System.Threading.Tasks;

namespace ChronoArkGameBridge
{
    // The request owns the command lease until it has received and stored this result.
    // Only admission is cancellable from another thread. Step and Stop run on the frame owner.
    internal sealed class WorldFrameSettlementEngine<TResult> where TResult : class
    {
        internal enum Exit { QueueTimeout, QueueCancelled, Deadline, Stopped, Fault }

        internal sealed class Work
        {
            internal readonly TaskCompletionSource<TResult> Completion =
                new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal Func<Work, Func<bool, TResult>> Trigger;
            internal Func<Exit, Exception, TResult> Abort;
            internal Func<bool, TResult> Probe;
            internal Action Cleanup;
            internal long EnqueuedAt;
            internal long StartedAt;
            private long deadline;
            internal long Deadline
            {
                get { return Interlocked.Read(ref deadline); }
                set { Interlocked.Exchange(ref deadline, value); }
            }
            internal volatile bool WaitExpired;
            internal long TriggerMs;
            internal long TotalMs;
            internal int FrameCount;
            internal int CaptureCount;
            internal bool Started;
            internal bool StopRequested;
            internal bool CompleteInTriggerFrame;
            internal CancellationToken AdmissionToken;

            internal string TimingSummary()
            {
                long queueMs = Started ? StartedAt - EnqueuedAt : TotalMs;
                return "enqueueMs=" + queueMs + "; triggerMs=" + TriggerMs +
                    "; frameCount=" + FrameCount + "; captureCount=" + CaptureCount + "; totalMs=" + TotalMs;
            }
        }

        private readonly object gate = new object();
        private readonly Func<long> now;
        private Work queued;
        private Work active;
        private bool stopped;
        private bool stepping;
        private int? lastFrame;

        internal WorldFrameSettlementEngine(Func<long> now)
        {
            this.now = now;
        }

        internal bool HasQueuedWork
        {
            get { lock (gate) return queued != null; }
        }

        internal Work Enqueue(int queueBudget, Func<Work, Func<bool, TResult>> trigger,
            Func<Exit, Exception, TResult> abort, CancellationToken admissionToken = default(CancellationToken))
        {
            var work = new Work { EnqueuedAt = now(), AdmissionToken = admissionToken, Trigger = trigger, Abort = abort };
            work.Deadline = work.EnqueuedAt + queueBudget;
            lock (gate)
            {
                if (!stopped && !admissionToken.IsCancellationRequested)
                {
                    if (queued != null || active != null)
                        throw new InvalidOperationException("World settlement requires the single-write lease.");
                    queued = work;
                    return work;
                }
            }
            Complete(work, abort(Exit.QueueCancelled, null));
            return work;
        }

        // Wall clock only. Unity can stop advancing both frames and the injected
        // frame clock. A trigger can extend its deadline once for a walk/load.
        internal static bool WaitForCompletion(Work work, System.Diagnostics.Stopwatch elapsed, int graceMs)
        {
            var task = work.Completion.Task;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                long deadline = work.Deadline;
                long remaining = deadline - work.EnqueuedAt + graceMs - elapsed.ElapsedMilliseconds;
                if (task.Wait((int)Math.Max(0, Math.Min(int.MaxValue, remaining)))) return true;
                if (work.Deadline <= deadline) break;
            }
            work.WaitExpired = true;
            return task.IsCompleted;
        }

        internal void CancelQueued(Work work, bool timedOut)
        {
            lock (gate)
            {
                if (!ReferenceEquals(queued, work)) return;
                queued = null;
            }
            Complete(work, work.Abort(timedOut ? Exit.QueueTimeout : Exit.QueueCancelled, null));
        }

        internal void Step(int frame)
        {
            if (stepping || lastFrame == frame) return;
            lastFrame = frame;
            Work work;
            Exit? queueExit = null;
            lock (gate)
            {
                if (stopped) return;
                if (active == null && queued != null)
                {
                    active = queued;
                    queued = null;
                    active.StartedAt = now();
                    if (active.AdmissionToken.IsCancellationRequested) queueExit = Exit.QueueCancelled;
                    else if (active.StartedAt >= active.Deadline) queueExit = Exit.QueueTimeout;
                    active.Started = !queueExit.HasValue;
                }
                work = active;
            }
            if (work == null) return;
            stepping = true;
            try
            {
                if (queueExit.HasValue)
                {
                    Finish(work, work.Abort(queueExit.Value, null));
                    return;
                }

                work.FrameCount++;
                if (work.FrameCount == 1)
                {
                    try { work.Probe = work.Trigger(work); }
                    finally { work.TriggerMs = now() - work.StartedAt; }
                }
                if (work.StopRequested) return;
                if (work.FrameCount == 1 && !work.CompleteInTriggerFrame && now() < work.Deadline) return;
                bool deadline = now() >= work.Deadline;
                TResult result = work.Probe(deadline);
                if (!work.StopRequested && (result != null || deadline))
                    Finish(work, result ?? work.Abort(Exit.Deadline, null));
            }
            catch (Exception ex)
            {
                if (!work.StopRequested) Finish(work, work.Abort(Exit.Fault, ex));
            }
            finally
            {
                stepping = false;
                if (work.StopRequested) Finish(work, work.Abort(Exit.Stopped, null));
            }
        }

        internal void Resume()
        {
            lock (gate) stopped = false;
        }

        internal void Stop()
        {
            Work pending;
            Work running;
            lock (gate)
            {
                stopped = true;
                pending = queued;
                queued = null;
                running = active;
                if (running != null) running.StopRequested = true;
            }
            if (pending != null) Complete(pending, pending.Abort(Exit.QueueCancelled, null));
            // A synchronous native callback can stop the engine before Trigger has installed cleanup.
            if (running != null && !stepping) Finish(running, running.Abort(Exit.Stopped, null));
        }

        private void Finish(Work work, TResult result)
        {
            lock (gate)
            {
                if (!ReferenceEquals(active, work)) return;
                active = null;
            }
            try
            {
                if (work.Cleanup != null) work.Cleanup();
            }
            catch (Exception ex)
            {
                result = work.Abort(Exit.Fault, ex);
            }
            Complete(work, result);
        }

        private void Complete(Work work, TResult result)
        {
            work.TotalMs = now() - work.EnqueuedAt;
            work.Completion.SetResult(result);
        }
    }
}
