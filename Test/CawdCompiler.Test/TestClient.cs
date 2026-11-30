namespace CSharpV.Cawd.Compiler.Test;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using CSharpV.Cawd.Interface;

// A client of the compiler, connected to one of its pipes.
internal sealed class TestClient : IDisposable
{
    #region Init
    public TestClient(string pipeName)
    {
        Pipe = new(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        Pipe.Connect(Sample.WaitTimeout);
    }
    #endregion

    public void Send(byte[] bytes)
    {
        Pipe.Write(bytes);
        Pipe.Flush();
    }

    public Notification ReadNotification()
    {
        byte[] Buffer = new byte[4];
        ReadExactly(Buffer);
        return DataExchange.TryGetNotification(Buffer, out Notification Decoded) ? Decoded : Notification.None;
    }

    // Reads the notifications until Ready, and returns those that were read before.
    public List<Notification> ReadUntilReady()
    {
        List<Notification> NotificationList = [];
        Notification Decoded;

        while ((Decoded = ReadNotification()) != Notification.Ready)
            NotificationList.Add(Decoded);

        return NotificationList;
    }

    public VerificationResult ReadResult()
    {
        byte[] Header = new byte[Constants.FrameHeaderSize];
        ReadExactly(Header);

        if (!DataExchange.TryGetFrameLength(Header, isRequest: false, out int Length))
            throw new InvalidDataException("The result has an invalid length.");

        byte[] Frame = new byte[Constants.FrameHeaderSize + Length];
        Header.CopyTo(Frame, 0);
        ReadExactly(Frame.AsSpan(Constants.FrameHeaderSize));

        return DataExchange.ToVerificationResult(Frame);
    }

    // Returns the bytes obtained from a single read.
    public byte[] ReadOnce()
    {
        byte[] Buffer = new byte[Constants.PipeSize];
        using CancellationTokenSource TimeoutSource = new(Sample.WaitTimeout);
        int Count = Pipe.ReadAsync(Buffer, TimeoutSource.Token).AsTask().GetAwaiter().GetResult();

        return Buffer[..Count];
    }

    // Returns true if the compiler closed the connection before sending anything else.
    public bool IsClosedByCompiler()
    {
        byte[] Buffer = new byte[1];
        using CancellationTokenSource TimeoutSource = new(Sample.WaitTimeout);

        try
        {
            return Pipe.ReadAsync(Buffer, TimeoutSource.Token).AsTask().GetAwaiter().GetResult() == 0;
        }
        catch (IOException)
        {
            return true;
        }
    }

    public void Dispose()
        => Pipe.Dispose();

    private void ReadExactly(Span<byte> buffer)
    {
        using CancellationTokenSource TimeoutSource = new(Sample.WaitTimeout);
        byte[] Bytes = new byte[buffer.Length];
        Pipe.ReadExactlyAsync(Bytes, TimeoutSource.Token).AsTask().GetAwaiter().GetResult();
        Bytes.CopyTo(buffer);
    }

    private readonly NamedPipeClientStream Pipe;
}
