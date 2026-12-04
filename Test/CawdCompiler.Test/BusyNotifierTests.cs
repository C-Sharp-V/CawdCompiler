namespace CSharpV.Cawd.Compiler.Test;

using System;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

[TestFixture]
internal sealed class BusyNotifierTests
{
    [Test]
    public void TestNoNotificationWithoutBeat()
    {
        using ControlledStream Stream = new();
        BusyNotifier Notifier = new(Stream);
        Thread.Sleep(WaitedInterval);

        bool IsSent = Notifier.TrySend();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(IsSent, Is.False);
        Assert.That(Stream.WriteCount, Is.Zero);
    }

    [Test]
    public void TestNoNotificationBeforeInterval()
    {
        using ControlledStream Stream = new();
        BusyNotifier Notifier = new(Stream);
        Notifier.Beat();

        bool IsSent = Notifier.TrySend();

        Assert.That(IsSent, Is.False);
    }

    // The interval is counted from the previous notification, not from the creation of the notifier.
    [Test]
    public void TestNoNotificationBeforeIntervalSincePrevious()
    {
        using ControlledStream Stream = new();
        BusyNotifier Notifier = new(Stream);
        Notifier.Beat();
        Thread.Sleep(WaitedInterval);

        bool IsFirstSent = Notifier.TrySend();
        Stream.CompleteWrite();
        Notifier.Beat();
        bool IsSecondSent = Notifier.TrySend();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(IsFirstSent, Is.True);
        Assert.That(IsSecondSent, Is.False);
        Assert.That(Stream.WriteCount, Is.EqualTo(1));
    }

    [Test]
    public void TestPendingNotificationIsNotWaited()
    {
        using ControlledStream Stream = new();
        BusyNotifier Notifier = new(Stream);
        Notifier.Beat();
        Thread.Sleep(WaitedInterval);

        bool IsFirstSent = Notifier.TrySend();
        Notifier.Beat();
        Thread.Sleep(WaitedInterval);
        bool IsSecondSent = Notifier.TrySend();
        Stream.CompleteWrite();
        bool IsThirdSent = Notifier.TrySend();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(IsFirstSent, Is.True);
        Assert.That(IsSecondSent, Is.False);
        Assert.That(IsThirdSent, Is.True);
        Assert.That(Stream.WriteCount, Is.EqualTo(2));
        Assert.That(Notifier.HasFailed, Is.False);
    }

    [Test]
    public void TestWaitForPendingWrite()
    {
        using ControlledStream Stream = new();
        BusyNotifier Notifier = new(Stream);
        Notifier.Beat();
        Thread.Sleep(WaitedInterval);
        _ = Notifier.TrySend();

        Task Completion = Task.Run(() =>
        {
            Thread.Sleep(200);
            Stream.CompleteWrite();
        });
        Notifier.WaitForPendingWrite();
        Completion.Wait();

        Assert.That(Notifier.HasFailed, Is.False);
    }

    [Test]
    public void TestWaitForFailedWrite()
    {
        using ControlledStream Stream = new();
        BusyNotifier Notifier = new(Stream);
        Notifier.Beat();
        Thread.Sleep(WaitedInterval);
        _ = Notifier.TrySend();

        Stream.FailWrite();
        Notifier.WaitForPendingWrite();
        bool HasFailedAfterWait = Notifier.HasFailed;
        Notifier.Beat();
        Thread.Sleep(WaitedInterval);
        bool IsSent = Notifier.TrySend();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(HasFailedAfterWait, Is.True);
        Assert.That(IsSent, Is.False);
        Assert.That(Stream.WriteCount, Is.EqualTo(1));
    }

    [Test]
    public void TestWaitWithoutPendingWrite()
    {
        using ControlledStream Stream = new();
        BusyNotifier Notifier = new(Stream);

        Notifier.WaitForPendingWrite();

        Assert.That(Notifier.HasFailed, Is.False);
    }

    private static readonly TimeSpan WaitedInterval = BusyNotifier.Interval + TimeSpan.FromMilliseconds(100);
}
