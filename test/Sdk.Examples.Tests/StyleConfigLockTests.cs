namespace Sdk.Examples.Tests;

using ktsu.Sdk.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

/// <summary>
/// Unit coverage for the cross-process lock the style-config sync task takes.
/// </summary>
[TestClass]
public sealed class StyleConfigLockTests
{
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromSeconds(5);

    [TestMethod]
    public void Acquire_TakesAFreeLock()
    {
        string name = UniqueName();

        StyleConfigLockOutcome outcome = StyleConfigLock.Acquire(name, ShortTimeout, out Mutex? mutex, out bool held, out _);

        try
        {
            Assert.AreEqual(StyleConfigLockOutcome.Acquired, outcome);
            Assert.IsTrue(held);
            Assert.IsNotNull(mutex);
        }
        finally
        {
            Release(mutex, held);
        }
    }

    /// <summary>
    /// When a node dies holding the lock, the next waiter owns the mutex after
    /// <see cref="AbandonedMutexException"/>. It has to be reported as held so the task releases it;
    /// otherwise every other node waits out the whole timeout on every sync (ktsu-dev/Sdk#65).
    /// </summary>
    [TestMethod]
    public void Acquire_RecoversAnAbandonedLock_AndReleasingItFreesItForOthers()
    {
        string name = UniqueName();
        AbandonOnAnotherThread(name);

        StyleConfigLockOutcome outcome = StyleConfigLock.Acquire(name, ShortTimeout, out Mutex? mutex, out bool held, out _);
        Release(mutex, held);

        Assert.IsTrue(CanAcquireOnAnotherThread(name, ShortTimeout), "Another node should get the lock as soon as the task is done with it.");
        Assert.AreEqual(StyleConfigLockOutcome.RecoveredAbandoned, outcome);
        Assert.IsTrue(held, "WaitOne grants ownership when it reports abandonment, so the lock is held.");
    }

    private static string UniqueName() => StyleConfigContent.BuildMutexName("lock-test-" + Guid.NewGuid().ToString("N"));

    private static void Release(Mutex? mutex, bool held)
    {
        if (mutex is null)
        {
            return;
        }

        if (held)
        {
            mutex.ReleaseMutex();
        }

        mutex.Dispose();
    }

    /// <summary>Takes the mutex on a thread that then exits without releasing it.</summary>
    private static void AbandonOnAnotherThread(string name)
    {
        Thread thread = new(() =>
        {
            Mutex mutex = new(false, name);
            mutex.WaitOne();
        });
        thread.Start();
        thread.Join();
    }

    private static bool CanAcquireOnAnotherThread(string name, TimeSpan timeout)
    {
        bool acquired = false;
        Thread thread = new(() =>
        {
            using Mutex mutex = new(false, name);
            try
            {
                acquired = mutex.WaitOne(timeout);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }

            if (acquired)
            {
                mutex.ReleaseMutex();
            }
        });
        thread.Start();
        thread.Join();
        return acquired;
    }
}
