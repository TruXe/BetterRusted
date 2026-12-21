using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using BetterRusted.Logging;

namespace BetterRusted.Threading
{
    /// <summary>
    /// Runs work on the game's main thread. Background code posts work here; the queue is drained once per server frame
    /// within a time budget. Every Unity and Rust API call must happen on the main thread.
    /// </summary>
    public static class MainThread
    {
        private static readonly ConcurrentQueue<Action> Queue = new ConcurrentQueue<Action>();
        private static int _mainThreadId = -1;
        private static long _budgetTicks = Stopwatch.Frequency / 500;
        private static long _executed;
        private static long _failed;

        /// <summary>True once <see cref="Initialize"/> has captured the main thread.</summary>
        public static bool IsInitialized => _mainThreadId != -1;

        /// <summary>True when called from the game's main thread.</summary>
        public static bool IsMainThread => Thread.CurrentThread.ManagedThreadId == _mainThreadId;

        /// <summary>Work items waiting to run.</summary>
        public static int PendingCount => Queue.Count;

        /// <summary>Total work items executed.</summary>
        public static long ExecutedCount => Interlocked.Read(ref _executed);

        /// <summary>Total work items that threw.</summary>
        public static long FailedCount => Interlocked.Read(ref _failed);

        /// <summary>Captures the calling thread as the main thread. Call once from the main thread at bootstrap.</summary>
        internal static void Initialize(double frameBudgetMs)
        {
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            SetBudget(frameBudgetMs);
        }

        /// <summary>Changes the per-frame time budget.</summary>
        internal static void SetBudget(double frameBudgetMs) =>
            Interlocked.Exchange(ref _budgetTicks, (long)(Stopwatch.Frequency * frameBudgetMs / 1000.0));

        /// <summary>Queues fire-and-forget work for the main thread. Exceptions are logged.</summary>
        public static void Post(Action action)
        {
            if (action == null)
            {
                throw new ArgumentNullException(nameof(action));
            }
            Queue.Enqueue(action);
        }

        /// <summary>Runs <paramref name="func"/> on the main thread and completes with its result. Never wait on the returned task from the main thread.</summary>
        public static Task<T> Run<T>(Func<T> func)
        {
            if (func == null)
            {
                throw new ArgumentNullException(nameof(func));
            }
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Queue.Enqueue(() =>
            {
                try
                {
                    tcs.TrySetResult(func());
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
            return tcs.Task;
        }

        /// <summary>Runs <paramref name="action"/> on the main thread and completes when it has run.</summary>
        public static Task Run(Action action) => Run(() =>
        {
            action();
            return true;
        });

        /// <summary>Throws when not on the main thread. Use at the top of every method that touches game state.</summary>
        public static void Assert(string operation)
        {
            if (IsInitialized && !IsMainThread)
            {
                throw new InvalidOperationException(operation + " must run on the main thread; use MainThread.Run.");
            }
        }

        /// <summary>Drains queued work within the frame budget. Called by the server tick patch on the main thread.</summary>
        internal static void Drain()
        {
            var start = Stopwatch.GetTimestamp();
            var budget = Interlocked.Read(ref _budgetTicks);
            while (Queue.TryDequeue(out var action))
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref _failed);
                    BRLog.Error("MainThread", "Queued work failed", ex);
                }
                Interlocked.Increment(ref _executed);
                if (Stopwatch.GetTimestamp() - start > budget)
                {
                    break;
                }
            }
        }

        /// <summary>Resets state. Test use only.</summary>
        internal static void ResetForTests()
        {
            while (Queue.TryDequeue(out _))
            {
            }
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
        }
    }
}
