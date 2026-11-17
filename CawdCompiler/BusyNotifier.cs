namespace CSharpV.Cawd.Compiler;

using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CSharpV.Cawd.Interface;

/// <summary>
/// Records the activity that the engine reports during a verification, and sends <see cref="Notification.Busy"/> notifications to the client accordingly.
/// </summary>
/// <param name="stream">The client pipe.</param>
/// <remarks>
/// The instance is created when the <see cref="Notification.Received"/> notification is written, which counts as the previous notification for the first <see cref="Notification.Busy"/>.
/// </remarks>
internal sealed class BusyNotifier(Stream stream)
{
    /// <summary>
    /// The interval between two <see cref="Notification.Busy"/> notifications.
    /// </summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(Constants.BusyInterval);

    #region Properties
    /// <summary>
    /// Gets a value indicating whether writing a notification failed, because the client has disconnected.
    /// </summary>
    public bool HasFailed { get; private set; }
    #endregion

    /// <summary>
    /// Records that the verification made progress. This method is the callback given to the engine: it never blocks and never throws.
    /// </summary>
    public void Beat()
        => Interlocked.Exchange(ref HasBeatFlag, 1);

    /// <summary>
    /// Starts writing a <see cref="Notification.Busy"/> notification, if the verification made progress since the previous notification, the interval has elapsed, and no notification is still being written.
    /// </summary>
    /// <returns><see langword="true"/> if a notification has been started; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="NotSupportedException">The stream doesn't support writing.</exception>
    /// <exception cref="ObjectDisposedException">The stream is closed.</exception>
    public bool TrySend()
    {
        if (PendingWrite is not null)
        {
            if (!PendingWrite.IsCompleted)
                return false;

            CompletePendingWrite();
        }

        // The flag is consumed last, so that a heartbeat recorded before the interval has elapsed is kept for the next call.
        if (HasFailed ||

            // Stryker disable once Equality : < and <= differ only when the elapsed time equals the interval to the tick, which no test can arrange.
            Stopwatch.GetElapsedTime(LastNotification) < Interval ||
            Interlocked.Exchange(ref HasBeatFlag, 0) == 0)
        {
            return false;
        }

        LastNotification = Stopwatch.GetTimestamp();
        PendingWrite = stream.WriteAsync(BusyBytes).AsTask();
        return true;
    }

    /// <summary>
    /// Waits until the notification still being written, if any, is written or has failed.
    /// </summary>
    public void WaitForPendingWrite()
    {
        if (PendingWrite is null)
            return;

        _ = Task.WaitAny(PendingWrite);
        CompletePendingWrite();
    }

    private void CompletePendingWrite()
    {
        Debug.Assert(PendingWrite is not null, "A write is pending.");

        if (!PendingWrite.IsCompletedSuccessfully)
        {
            // Reading the exception marks it as observed.
            _ = PendingWrite.Exception;
            HasFailed = true;
        }

        PendingWrite = null;
    }

    private static readonly byte[] BusyBytes = DataExchange.GetNotificationBytes(Notification.Busy);
    private int HasBeatFlag;
    private long LastNotification = Stopwatch.GetTimestamp();
    private Task? PendingWrite;
}
