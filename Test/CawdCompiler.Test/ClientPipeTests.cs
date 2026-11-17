namespace CSharpV.Cawd.Compiler.Test;

using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading;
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
        ClientPipe Pipe = new($"CawdCompilerTest-{Guid.NewGuid():N}", ClientPipe.CreateServer);
        Pipe.Dispose();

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

        Assert.That(() => ReadUntilFrame(Pipe), Throws.TypeOf<EndOfStreamException>().With.Message.EqualTo("The client disconnected before the request was complete."));
    }

    // The wait for a client fails: the failure is reported, rather than the error of reading a pipe that is not connected.
    [Test]
    public void TestConnectionFailure()
    {
        using ClientPipe Pipe = new($"CawdCompilerTest-{Guid.NewGuid():N}", ClientPipe.CreateServer);

        Pipe.Stream.SafePipeHandle.Dispose();

        Assert.That(() => ReadUntilFrame(Pipe), Throws.TypeOf<IOException>());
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

        Assume.That(() => ReadUntilFrame(Pipe), Throws.TypeOf<EndOfStreamException>());
        Pipe.Disconnect();
        Pipe.Reconnect();
        using NamedPipeClientStream NextClient = new(".", PipeName, PipeDirection.InOut);
        NextClient.Connect(Sample.WaitTimeout);
        bool IsConnected = WaitForConnection(Pipe);

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(IsConnected, Is.True);
        Assert.That(CreationCount, Is.EqualTo(1));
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

    private static void ReadUntilFrame(ClientPipe pipe)
    {
        Stopwatch Elapsed = Stopwatch.StartNew();

        while (!pipe.TryReadFrame(out _) && Elapsed.Elapsed < Sample.WaitTimeout)
            Thread.Sleep(10);
    }

    private static bool WaitForConnection(ClientPipe pipe)
    {
        Stopwatch Elapsed = Stopwatch.StartNew();

        while (!pipe.Stream.IsConnected && Elapsed.Elapsed < Sample.WaitTimeout)
            Thread.Sleep(10);

        return pipe.Stream.IsConnected;
    }
}
