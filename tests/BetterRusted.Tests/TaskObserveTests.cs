using BetterRusted.Threading;
using NUnit.Framework;

namespace BetterRusted.Tests;

[NonParallelizable]
public class TaskObserveTests
{
    private static int Count(bool observe)
    {
        var count = 0;
        EventHandler<UnobservedTaskExceptionEventArgs> handler = (_, e) =>
        {
            if (e.Exception?.InnerException is IOException) Interlocked.Increment(ref count);
        };
        TaskScheduler.UnobservedTaskException += handler;
        try
        {
            Abandon(observe);
            for (var i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= handler;
        }
        return count;
    }

    // Like the admin server's read: the task is abandoned after a timeout and fails later when the connection closes.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void Abandon(bool observe)
    {
        var tcs = new TaskCompletionSource<int>();
        if (observe) tcs.Task.Observe();
        tcs.SetException(new IOException("Unable to read data from the transport connection"));
    }

    [Test]
    public void AbandonedFailedTaskIsReportedUnlessObserved()
    {
        Assert.That(Count(false), Is.EqualTo(1), "without Observe the runtime reports it (what the console showed)");
        Assert.That(Count(true), Is.EqualTo(0));
    }
}
