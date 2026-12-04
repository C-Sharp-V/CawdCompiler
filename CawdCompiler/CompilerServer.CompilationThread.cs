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

    /// <summary>
    /// Reads the data of a request. The buffer grows as the data arrives, so that a corrupted length doesn't cause a large allocation.
    /// </summary>
    /// <param name="pipe">The client pipe.</param>
    /// <param name="dataLength">The length of the data, as given in the header of the request.</param>
    /// <returns>The data, exactly <paramref name="dataLength"/> bytes.</returns>
    /// <exception cref="EndOfStreamException">The client disconnected before the data was complete.</exception>
    /// <exception cref="OperationCanceledException">No data arrived for the transfer timeout.</exception>
    /// <exception cref="IOException">The pipe cannot be read.</exception>
    internal byte[] ReadData(Stream pipe, int dataLength)
    {
        byte[] Data = new byte[Math.Min(dataLength, Constants.PipeSize)];
        int Offset = 0;

        while (Offset < dataLength)
        {
            if (Offset == Data.Length)
                Array.Resize(ref Data, (int)Math.Min(Data.Length * 2L, dataLength));

            Offset += ReadPart(pipe, Data.AsMemory(Offset));
        }

        return Data;
    }

    /// <summary>
    /// Writes the <see cref="Notification.Ready"/> notification followed by the frame of the result. The notification and the beginning of the frame are written at once, up to <see cref="Constants.PipeSize"/> bytes in all, so that a client that polls the pipe doesn't read the notification before the frame is available, and so that the first write fits in the buffer of the pipe. The rest of a frame larger than the pipe is written as the client reads it, in parts of at most <see cref="Constants.PipeSize"/> bytes.
    /// </summary>
    /// <param name="pipe">The client pipe.</param>
    /// <param name="frame">The frame of the result.</param>
    /// <exception cref="OperationCanceledException">The client didn't read a part of the result for the transfer timeout.</exception>
    /// <exception cref="IOException">The pipe cannot be written.</exception>
    internal void WriteResult(Stream pipe, byte[] frame)
    {
        byte[] ReadyBytes = DataExchange.GetNotificationBytes(Notification.Ready);
        int FirstLength = Math.Min(frame.Length, Constants.PipeSize - ReadyBytes.Length);
        byte[] FirstPart = [.. ReadyBytes, .. frame.AsSpan(0, FirstLength)];

        WritePart(pipe, FirstPart);
        int Offset = FirstLength;

        while (Offset < frame.Length)
        {
            int Length = Math.Min(Constants.PipeSize, frame.Length - Offset);
            WritePart(pipe, frame.AsMemory(Offset, Length));
            Offset += Length;
        }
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
        BufferBlock Header = request.Header;

        if (!Header.IsSupported)
        {
            // The data is read first, so that a client still writing a large request can finish and read the notification.
            DiscardData(Pipe, request.DataLength);
            WriteNotification(Pipe, Notification.Rejected);
            WaitForClientDisconnect(Pipe);
            ReleasePipe(request.Pipe);
        }
        else
        {
            BufferBlock Block = Header with { Data = ReadData(Pipe, request.DataLength) };
            WriteNotification(Pipe, Notification.Received);

            VerificationResult Result = TryDeserialize(Block, out CodeBase? CodeBase, out VerificationResult InvalidResult)
                ? RunVerification(Pipe, Block.CompilationId, CodeBase)
                : InvalidResult;

            // A client of version 1.0 cannot read a frame larger than the pipe.
            byte[] Frame = DataExchange.GetVerificationResultBytes(Result, truncate: Block.MinorVersion == 0);
            WriteResult(Pipe, Frame);
            WaitForClientDisconnect(Pipe);

            // The summary triggers the analyzer to present the result, so it is written only after the analyzer has read it.
            if (CodeBase is not null)
                WriteSummary(CodeBase.TriggerFilePath, Block.CompilationId);

            ReleasePipe(request.Pipe);
        }
    }

    private void DiscardData(Stream pipe, int dataLength)
    {
        byte[] Buffer = new byte[Constants.PipeSize];
        int Remaining = dataLength;

        while (Remaining > 0)
            Remaining -= ReadPart(pipe, Buffer.AsMemory(0, Math.Min(Remaining, Buffer.Length)));
    }

    // A client that stops sending, or that disconnects, before the data is complete was interrupted. The exception is handled by the loop of the compilation thread, which releases the pipe.
    private int ReadPart(Stream pipe, Memory<byte> buffer)
    {
        using CancellationTokenSource TimeoutSource = new(platform.TransferTimeout);
        int Count = pipe.ReadAsync(buffer, TimeoutSource.Token).AsTask().GetAwaiter().GetResult();

        // Stryker disable once String : The exception is discarded by the loop of the compilation thread, so its message is never seen.
        if (Count == 0)
            throw new EndOfStreamException("The client disconnected before the request was complete.");

        ThreadBusy = true;
        return Count;
    }

    // A client that doesn't read was interrupted. The exception is handled by the loop of the compilation thread, which releases the pipe.
    private void WritePart(Stream pipe, ReadOnlyMemory<byte> part)
    {
        using CancellationTokenSource TimeoutSource = new(platform.TransferTimeout);
        pipe.WriteAsync(part, TimeoutSource.Token).AsTask().GetAwaiter().GetResult();
        ThreadBusy = true;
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
