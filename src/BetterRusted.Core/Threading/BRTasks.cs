using System.Threading;
using System.Threading.Tasks;

namespace BetterRusted.Threading
{
    /// <summary>Task helpers.</summary>
    public static class BRTasks
    {
        /// <summary>
        /// Marks a task that is no longer awaited (for example after a timeout) as observed, so a later failure is not reported
        /// as an unobserved task exception (the game logs those to the server console).
        /// </summary>
        public static void Observe(this Task task) =>
            task.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
    }
}
