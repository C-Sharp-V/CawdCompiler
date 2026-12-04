namespace CSharpV.Cawd.Compiler;

using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using CSharpV.Cawd.Interface;
using CSharpV.StrykerTools;

/// <content>
/// Contains the loop of the compilation threads.
/// </content>
internal sealed partial class CompilerServer
{
    private const int DisconnectBufferSize = 256;

    /// <summary>
    /// Runs the verification of a code base, and sends the <see cref="Notification.Busy"/> notifications while it runs.
    /// </summary>
    /// <param name="pipe">The client pipe.</param>
    /// <param name="compilationId">The compilation ID.</param>
    /// <param name="codeBase">The code base to verify.</param>
    /// <returns>The result of the verification.</returns>
    /// <exception cref="NotSupportedException">The stream doesn't support writing.</exception>
    /// <exception cref="ObjectDisposedException">The stream is closed.</exception>
    /// <exception cref="Exception">The engine failed: its exception is thrown again.</exception>
    /// <remarks>
    /// The engine calls the heartbeat from the thread that called Verify, and from the thread pool while Dafny runs. The heartbeat only records the activity, and the compilation thread is the only one that writes to the pipe.
    /// </remarks>
    internal VerificationResult RunVerification(Stream pipe, long compilationId, CodeBase codeBase)
    {
        BusyNotifier Notifier = new(pipe);
        using CancellationTokenSource Cancellation = new();
        CancellationToken Token = Cancellation.Token;

        Task<VerificationResult> VerifyTask = Task.Factory.StartNew(
            () => verify(compilationId, codeBase, Notifier.Beat, Token),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        while (!VerifyTask.IsCompleted)
        {
            _ = Task.WaitAny([VerifyTask], BusyNotifier.Interval);

            if (Notifier.TrySend())
                ThreadBusy = true;

            // A failed write means that the client has disconnected: the engine abandons the verification.
            if (Notifier.HasFailed && !Cancellation.IsCancellationRequested)
                Cancellation.Cancel();
        }

        Notifier.WaitForPendingWrite();
        return VerifyTask.GetAwaiter().GetResult();
    }

    // An exception is discarded, after the pipe held, if any, is disconnected.
    private void RunCompilationThread()
    {
        while (true)
        {
            TimeSpan SleepDuration = LoopDelay.Sleep();
            Debug.Assert(SleepDuration == LoopDelay, "The thread sleeps for the provided duration.");

            if (ExitRequested)
                return;

            ClientPipe? HeldPipe = null;

            try
            {
                if (TryGrabRequest(out RequestBuffer? Request))
                {
                    Debug.Assert(Request is not null);
                    HeldPipe = Request.Pipe;
                    HandleRequest(Request);
                }
            }
            catch (Exception args) when (args is not OutOfMemoryException)
            {
                if (ExitRequested)
                    return;

                if (HeldPipe is not null)
                    ReleasePipe(HeldPipe);
            }
        }
    }

    // Another compilation thread can remove the chosen request first, in which case the thread tries again with the remaining keys.
    private bool TryGrabRequest([NotNullWhen(true)] out RequestBuffer? request)
    {
        while (true)
        {
            long[] KeyList = [.. RequestTable.Keys];

            if (KeyList.Length == 0)
            {
                request = null;
                return false;
            }

            long Key = KeyList[RandomNumberGenerator.GetInt32(KeyList.Length)];

            if (RequestTable.TryRemove(Key, out request))
                return true;
        }
    }

    private void HandleRequest(RequestBuffer request)
    {
        Stream Pipe = request.Pipe.Stream;
        BufferBlock Block = request.Block;

        if (!Block.IsSupported)
        {
            WriteNotification(Pipe, Notification.Rejected);
            WaitForClientDisconnect(Pipe);
            ReleasePipe(request.Pipe);
        }
        else
        {
            WriteNotification(Pipe, Notification.Received);
            ThreadBusy = true;

            VerificationResult Result = TryDeserialize(Block, out CodeBase? CodeBase, out VerificationResult InvalidResult)
                ? RunVerification(Pipe, Block.CompilationId, CodeBase)
                : InvalidResult;
            byte[] Frame = DataExchange.GetVerificationResultBytes(Result, truncate: true);

            // A single write, so that a client that polls the pipe doesn't read the notification before the frame is available.
            Pipe.Write([.. DataExchange.GetNotificationBytes(Notification.Ready), .. Frame]);
            WaitForClientDisconnect(Pipe);

            // The summary triggers the analyzer to present the result, so it is written only after the analyzer has read it.
            if (CodeBase is not null)
                WriteSummary(CodeBase.TriggerFilePath, Block.CompilationId);

            ReleasePipe(request.Pipe);
        }
    }

    private static bool TryDeserialize(BufferBlock block, [NotNullWhen(true)] out CodeBase? codeBase, out VerificationResult invalidResult)
    {
        invalidResult = VerificationResult.Empty;

        try
        {
            codeBase = Serializer.DeserializeCodeBase(block.Data);
            return true;
        }
        catch (InvalidDataException args)
        {
            codeBase = null;
            invalidResult = VerificationResult.Empty with
            {
                CompilationId = block.CompilationId,
                Status = VerificationStatus.InvalidCodeBase,
                Message = $"The code base cannot be read: {args.Message}",
            };

            return false;
        }
    }

    // Write errors are ignored: the analyzer is responsible for providing a valid path.
    private static void WriteSummary(string triggerFilePath, long compilationId)
    {
        if (triggerFilePath.Length != 0)
        {
            try
            {
                File.WriteAllText(triggerFilePath, Summary.GenerateSummary(compilationId));
            }
            catch (Exception args) when (args is not OutOfMemoryException)
            {
                // The client finds no summary, and can retry later.
            }
        }
    }

    private static void WriteNotification(Stream pipe, Notification notification)
        => pipe.Write(DataExchange.GetNotificationBytes(notification));

    // The client reads what it needs, then disconnects. Data written by the client in the meantime is discarded.
    // A read that fails, rather than returning 0, is handled as an exception of the compilation thread, which also releases the pipe.
    private static void WaitForClientDisconnect(Stream pipe)
    {
        byte[] Buffer = new byte[DisconnectBufferSize];
        using CancellationTokenSource TimeoutSource = new(DisconnectTimeout);

        try
        {
            while (pipe.ReadAsync(Buffer, TimeoutSource.Token).AsTask().GetAwaiter().GetResult() > 0)
            {
            }
        }
        catch (OperationCanceledException)
        {
            // The client didn't disconnect in time.
        }
    }

    private void ReleasePipe(ClientPipe pipe)
    {
        pipe.Disconnect();
        OwnerTable[pipe.Name] = PipeOwner.None;
    }
}
