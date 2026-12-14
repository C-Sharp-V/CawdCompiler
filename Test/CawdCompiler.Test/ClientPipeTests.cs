namespace CSharpV.Cawd.Compiler.Test;

using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using CSharpV.Cawd.Interface;
using NUnit.Framework;

[TestFixture]
internal sealed class ClientPipeTests
{
    // Closing the handle alone leaves the stream connected, so Disconnect is called and throws: the error is ignored.
    [Test]
    public void TestDisconnectWithClosedHandle()
    {
        string PipeName = $"CawdCompilerTest-{Guid.NewGuid():N}";
        using ClientPipe Pipe = new(PipeName, ClientPipe.CreateServer);
        using NamedPipeClientStream Client = new(".", PipeName, PipeDirection.InOut);
        Client.Connect(Sample.WaitTimeout);
        bool IsConnected = WaitForConnection(Pipe);
        Pipe.Stream.SafePipeHandle.Dispose();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(IsConnected, Is.True);
        Assert.That(Pipe.Disconnect, Throws.Nothing);
    }

    [Test]
    public void TestDisposeTwice()
    {
        using ClientPipe Pipe = new($"CawdCompilerTest-{Guid.NewGuid():N}", ClientPipe.CreateServer);

        Assert.That(Pipe.Dispose, Throws.Nothing);
        Assert.That(Pipe.Dispose, Throws.Nothing);
    }

    [Test]
    public void TestClientDisconnectsDuringRequest()
    {
        string PipeName = $"CawdCompilerTest-{Guid.NewGuid():N}";
        using ClientPipe Pipe = new(PipeName, ClientPipe.CreateServer);

        using (NamedPipeClientStream Client = new(".", PipeName, PipeDirection.InOut))
        {
            Client.Connect(Sample.WaitTimeout);
            Client.WriteByte(0);
        }

        Assert.That(() => ReadUntilHeader(Pipe, out _), Throws.TypeOf<EndOfStreamException>().With.Message.EqualTo("The client disconnected before the header of the request was complete."));
    }

    // A length of 0 is valid for a result, but a request has at least the header that precedes its data.
    [Test]
    public void TestLengthTooShortForRequest()
    {
        string PipeName = $"CawdCompilerTest-{Guid.NewGuid():N}";
        using ClientPipe Pipe = new(PipeName, ClientPipe.CreateServer);
        using NamedPipeClientStream Client = new(".", PipeName, PipeDirection.InOut);
        Client.Connect(Sample.WaitTimeout);
        Client.Write(new byte[Constants.FrameHeaderSize]);

        Assert.That(() => ReadUntilHeader(Pipe, out _), Throws.TypeOf<InvalidDataException>().With.Message.EqualTo("The length of the request is invalid."));
    }

    // The data that follows the header is left in the pipe, and nothing of a complete header is kept, so the next header is read from its beginning.
    [Test]
    public void TestHeaderLeavesData()
    {
        string PipeName = $"CawdCompilerTest-{Guid.NewGuid():N}";
        BufferBlock FirstBlock = BufferBlock.Default with { CompilationId = Sample.CompilationId, Data = Serializer.SerializeCodeBase(Sample.CodeBase) };
        BufferBlock SecondBlock = FirstBlock with { CompilationId = Sample.CompilationId + 1 };
        using ClientPipe Pipe = new(PipeName, ClientPipe.CreateServer);
        using NamedPipeClientStream Client = new(".", PipeName, PipeDirection.InOut);
        Client.Connect(Sample.WaitTimeout);
        Client.Write(Sample.CreateRequest(FirstBlock));
        Client.Write(Sample.CreateRequest(SecondBlock));

        BufferBlock FirstHeader = ReadUntilHeader(Pipe, out int FirstLength);
        byte[] FirstData = new byte[FirstLength];
        Pipe.Stream.ReadExactly(FirstData);
        BufferBlock SecondHeader = ReadUntilHeader(Pipe, out int SecondLength);

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(FirstHeader with { Data = FirstData }, Is.EqualTo(FirstBlock));
        Assert.That(SecondHeader, Is.EqualTo(SecondBlock with { Data = [] }));
        Assert.That(SecondLength, Is.EqualTo(SecondBlock.Data.Length));
    }

    // The wait for a client fails: the failure is reported, rather than the error of reading a pipe that is not connected.
    [Test]
    public void TestConnectionFailure()
    {
        using ClientPipe Pipe = new($"CawdCompilerTest-{Guid.NewGuid():N}", ClientPipe.CreateServer);

        Pipe.Stream.SafePipeHandle.Dispose();

        Assert.That(() => ReadUntilHeader(Pipe, out _), Throws.TypeOf<IOException>());
    }

    // A client that has left is the normal end of a request: the same server end is used for the next client.
    [Test]
    public void TestReconnectAfterClientLeftKeepsServer()
    {
        string PipeName = $"CawdCompilerTest-{Guid.NewGuid():N}";
        int CreationCount = 0;
        using ClientPipe Pipe = new(
            PipeName,
            name =>
            {
                CreationCount++;
                return ClientPipe.CreateServer(name);
            });

        using (NamedPipeClientStream Client = new(".", PipeName, PipeDirection.InOut))
        {
            Client.Connect(Sample.WaitTimeout);
            Client.WriteByte(0);
        }

        Assume.That(() => ReadUntilHeader(Pipe, out _), Throws.TypeOf<EndOfStreamException>());
        Pipe.Disconnect();
        Pipe.Reconnect();
        using NamedPipeClientStream NextClient = new(".", PipeName, PipeDirection.InOut);
        NextClient.Connect(Sample.WaitTimeout);
        bool IsConnected = WaitForConnection(Pipe);

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(IsConnected, Is.True);
        Assert.That(CreationCount, Is.EqualTo(1));
    }

    // The bytes of the incomplete header are discarded, so that the header of the next client is read from its beginning.
    [Test]
    public void TestReconnectAfterIncompleteHeader()
    {
        string PipeName = $"CawdCompilerTest-{Guid.NewGuid():N}";
        BufferBlock Block = BufferBlock.Default with { CompilationId = Sample.CompilationId, Data = Serializer.SerializeCodeBase(Sample.CodeBase) };
        byte[] Request = Sample.CreateRequest(Block);
        using ClientPipe Pipe = new(PipeName, ClientPipe.CreateServer);

        using (NamedPipeClientStream Client = new(".", PipeName, PipeDirection.InOut))
        {
            Client.Connect(Sample.WaitTimeout);
            Client.Write(Request.AsSpan(0, Constants.RequestHeaderSize / 2));
        }

        Assume.That(() => ReadUntilHeader(Pipe, out _), Throws.TypeOf<EndOfStreamException>());
        Pipe.Reconnect();
        using NamedPipeClientStream NextClient = new(".", PipeName, PipeDirection.InOut);
        NextClient.Connect(Sample.WaitTimeout);
        NextClient.Write(Request);
        BufferBlock Header = ReadUntilHeader(Pipe, out int DataLength);

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Header, Is.EqualTo(Block with { Data = [] }));
        Assert.That(DataLength, Is.EqualTo(Block.Data.Length));
    }

    // The client of a replaced request is still connected when the pipe is reconnected.
    [Test]
    public void TestReconnectDisconnectsClient()
    {
        string PipeName = $"CawdCompilerTest-{Guid.NewGuid():N}";
        using ClientPipe Pipe = new(PipeName, ClientPipe.CreateServer);
        using NamedPipeClientStream Client = new(".", PipeName, PipeDirection.InOut);
        Client.Connect(Sample.WaitTimeout);
        bool IsConnectedBefore = WaitForConnection(Pipe);

        Pipe.Reconnect();
        bool IsConnectedAfter = Pipe.Stream.IsConnected;

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(IsConnectedBefore, Is.True);
        Assert.That(IsConnectedAfter, Is.False);
    }

    // Closing the handle alone leaves the stream connected: only disposing the failed server end changes that.
    [Test]
    public void TestReconnectDisposesFailedServer()
    {
        string PipeName = $"CawdCompilerTest-{Guid.NewGuid():N}";
        using ClientPipe Pipe = new(PipeName, ClientPipe.CreateServer);
        using NamedPipeClientStream Client = new(".", PipeName, PipeDirection.InOut);
        Client.Connect(Sample.WaitTimeout);
        bool IsConnected = WaitForConnection(Pipe);
        NamedPipeServerStream FailedServer = Pipe.Stream;
        FailedServer.SafePipeHandle.Dispose();
        bool IsConnectedBefore = FailedServer.IsConnected;

        Pipe.Reconnect();
        bool IsConnectedAfter = FailedServer.IsConnected;

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(IsConnected, Is.True);
        Assert.That(IsConnectedBefore, Is.True);
        Assert.That(IsConnectedAfter, Is.False);
        Assert.That(Pipe.Stream, Is.Not.SameAs(FailedServer));
    }

    private static BufferBlock ReadUntilHeader(ClientPipe pipe, out int dataLength)
    {
        Stopwatch Elapsed = Stopwatch.StartNew();
        BufferBlock? Header;

        while (!pipe.TryReadHeader(out Header, out dataLength) && Elapsed.Elapsed < Sample.WaitTimeout)
            Thread.Sleep(10);

        return Header ?? BufferBlock.Default;
    }

    private static bool WaitForConnection(ClientPipe pipe)
    {
        Stopwatch Elapsed = Stopwatch.StartNew();

        while (!pipe.Stream.IsConnected && Elapsed.Elapsed < Sample.WaitTimeout)
            Thread.Sleep(10);

        return pipe.Stream.IsConnected;
    }
}
