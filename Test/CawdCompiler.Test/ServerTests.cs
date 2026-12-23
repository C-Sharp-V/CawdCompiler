namespace CSharpV.Cawd.Compiler.Test;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using CSharpV.Cawd.Interface;
using NUnit.Framework;

[TestFixture]
[Parallelizable(ParallelScope.Children)]
internal sealed class ServerTests
{
    // The transfer timeout is shortened, so that the tests of an interrupted transfer don't wait for the default timeout.
    private static readonly ServerPlatform ShortTransferPlatform = ServerPlatform.Default with { TransferTimeout = TimeSpan.FromSeconds(1) };

    // The delay between the parts of a slow transfer: much shorter than the inactivity timeout of the server host, but repeated over a longer time.
    private static readonly TimeSpan SlowTransferDelay = TimeSpan.FromMilliseconds(500);

    [Test]
    public void TestDefaultTransferTimeout()
        => Assert.That(ServerPlatform.Default.TransferTimeout, Is.EqualTo(TimeSpan.FromSeconds(Constants.TransferTimeout)));

    [Test]
    public void TestVerified()
    {
        CodeBase? ReceivedCodeBase = null;
        using ServerHost Host = new((id, codeBase, heartbeat, token) =>
        {
            ReceivedCodeBase = codeBase;
            return Sample.Verified(id);
        });
        using TestClient Client = Host.Connect();

        Client.Send(Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase));
        Notification First = Client.ReadNotification();
        Notification Second = Client.ReadNotification();
        VerificationResult Result = Client.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(First, Is.EqualTo(Notification.Received));
        Assert.That(Second, Is.EqualTo(Notification.Ready));
        Assert.That(Result, Is.EqualTo(Sample.Verified(Sample.CompilationId)));
        Assert.That(ReceivedCodeBase, Is.EqualTo(Sample.CodeBase));
    }

    [Test]
    public void TestBusy()
    {
        using ServerHost Host = new((id, codeBase, heartbeat, token) =>
        {
            Stopwatch Elapsed = Stopwatch.StartNew();

            while (Elapsed.Elapsed < TimeSpan.FromSeconds(3))
            {
                heartbeat();
                Thread.Sleep(100);
            }

            return Sample.Verified(id);
        });
        using TestClient Client = Host.Connect();

        Client.Send(Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase));
        Notification First = Client.ReadNotification();
        List<Notification> NotificationList = Client.ReadUntilReady();
        VerificationResult Result = Client.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(First, Is.EqualTo(Notification.Received));
        Assert.That(NotificationList, Is.Not.Empty.And.All.EqualTo(Notification.Busy));
        Assert.That(Result, Is.EqualTo(Sample.Verified(Sample.CompilationId)));
    }

    [Test]
    public void TestNoBusyWithoutHeartbeat()
    {
        using ServerHost Host = new((id, codeBase, heartbeat, token) =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(1.5));
            return Sample.Verified(id);
        });
        using TestClient Client = Host.Connect();

        Client.Send(Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase));
        Notification First = Client.ReadNotification();
        List<Notification> NotificationList = Client.ReadUntilReady();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(First, Is.EqualTo(Notification.Received));
        Assert.That(NotificationList, Is.Empty);
    }

    [Test]
    public void TestRejected()
    {
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id));
        Notification Rejected;

        using (TestClient Client = Host.Connect())
        {
            Client.Send(Sample.CreateRequest(BufferBlock.Default with { MajorVersion = 2, CompilationId = Sample.CompilationId }));
            Rejected = Client.ReadNotification();
        }

        // The pipe is reconnected once the rejected client has disconnected.
        using TestClient NextClient = Host.Connect();
        NextClient.Send(Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase));
        Notification Received = NextClient.ReadNotification();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Rejected, Is.EqualTo(Notification.Rejected));
        Assert.That(Received, Is.EqualTo(Notification.Received));
    }

    [Test]
    public void TestInvalidCodeBase()
    {
        bool IsVerifyCalled = false;
        using ServerHost Host = new((id, codeBase, heartbeat, token) =>
        {
            IsVerifyCalled = true;
            return Sample.Verified(id);
        });
        using TestClient Client = Host.Connect();

        Client.Send(Sample.CreateRequest(BufferBlock.Default with { CompilationId = Sample.CompilationId, Data = [0xFF, 0xFF, 0xFF, 0xFF, 0xFF] }));
        Notification First = Client.ReadNotification();
        Notification Second = Client.ReadNotification();
        VerificationResult Result = Client.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(First, Is.EqualTo(Notification.Received));
        Assert.That(Second, Is.EqualTo(Notification.Ready));
        Assert.That(Result.CompilationId, Is.EqualTo(Sample.CompilationId));
        Assert.That(Result.Status, Is.EqualTo(VerificationStatus.InvalidCodeBase));
        Assert.That(Result.Message, Does.StartWith("The code base cannot be read: "));
        Assert.That(IsVerifyCalled, Is.False);
    }

    // A client of version 1.0 cannot read a frame larger than the pipe.
    [Test]
    public void TestTruncatedResultForVersion10()
    {
        VerificationResult LargeResult = CreateLargeResult(Sample.CompilationId);
        using ServerHost Host = new((id, codeBase, heartbeat, token) => LargeResult);
        using TestClient Client = Host.Connect();

        Client.Send(Sample.CreateRequest(BufferBlock.Default with { MinorVersion = 0, CompilationId = Sample.CompilationId, Data = Serializer.SerializeCodeBase(Sample.CodeBase) }));
        _ = Client.ReadUntilReady();
        VerificationResult Result = Client.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Result.CompilationId, Is.EqualTo(Sample.CompilationId));
        Assert.That(Result.Status, Is.EqualTo(VerificationStatus.Failed));
        Assert.That(Result.IsTruncated, Is.True);
    }

    [Test]
    public void TestLargeResult()
    {
        VerificationResult LargeResult = CreateLargeResult(Sample.CompilationId);
        using ServerHost Host = new((id, codeBase, heartbeat, token) => LargeResult);
        using TestClient Client = Host.Connect();

        Client.Send(Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase));
        _ = Client.ReadUntilReady();
        VerificationResult Result = Client.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Result, Is.EqualTo(LargeResult));
        Assert.That(Result.IsTruncated, Is.False);
    }

    [Test]
    public void TestLargeRequest()
    {
        CodeBase LargeCodeBase = CreateLargeCodeBase();
        CodeBase? ReceivedCodeBase = null;
        using ServerHost Host = new((id, codeBase, heartbeat, token) =>
        {
            ReceivedCodeBase = codeBase;
            return Sample.Verified(id);
        });
        using TestClient Client = Host.Connect();

        Client.Send(Sample.CreateRequest(Sample.CompilationId, LargeCodeBase));
        Notification Received = Client.ReadNotification();
        _ = Client.ReadUntilReady();
        VerificationResult Result = Client.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Received, Is.EqualTo(Notification.Received));
        Assert.That(Result, Is.EqualTo(Sample.Verified(Sample.CompilationId)));
        Assert.That(ReceivedCodeBase, Is.EqualTo(LargeCodeBase));
    }

    // The client finishes writing only once the compiler has read the data, then it reads the notification.
    [Test]
    public void TestRejectedLargeRequest()
    {
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id));
        using TestClient Client = Host.Connect();

        Client.Send(Sample.CreateRequest(BufferBlock.Default with { MajorVersion = 2, CompilationId = Sample.CompilationId, Data = new byte[Constants.PipeSize * 3] }));
        Notification Rejected = Client.ReadNotification();

        Assert.That(Rejected, Is.EqualTo(Notification.Rejected));
    }

    [Test]
    public void TestRejectedClientStopsSending()
    {
        byte[] Request = Sample.CreateRequest(BufferBlock.Default with { MajorVersion = 2, CompilationId = Sample.CompilationId, Data = new byte[100] });
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id), platform: ShortTransferPlatform);
        using TestClient Client = Host.Connect();

        Client.Send(Request[..^1]);
        Stopwatch Elapsed = Stopwatch.StartNew();
        bool IsClosed = Client.IsClosedByCompiler();
        TimeSpan WaitTime = Elapsed.Elapsed;

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(IsClosed, Is.True);
        Assert.That(WaitTime, Is.GreaterThan(ShortTransferPlatform.TransferTimeout / 2));
    }

    // The client stays connected without sending the rest of the data: the compiler gives up after the transfer timeout, and serves the next client.
    [Test]
    public void TestClientStopsSendingData()
    {
        bool IsVerifyCalled = false;
        byte[] Request = Sample.CreateRequest(Sample.CompilationId, CreateLargeCodeBase());
        using ServerHost Host = new(
            (id, codeBase, heartbeat, token) =>
            {
                IsVerifyCalled |= id == Sample.CompilationId;
                return Sample.Verified(id);
            },
            platform: ShortTransferPlatform);
        VerificationResult Result;
        bool IsClosed;
        TimeSpan WaitTime;

        using (TestClient Client = Host.Connect())
        {
            Client.Send(Request.AsSpan(0, Constants.PipeSize).ToArray());
            Stopwatch Elapsed = Stopwatch.StartNew();
            IsClosed = Client.IsClosedByCompiler();
            WaitTime = Elapsed.Elapsed;
        }

        using (TestClient NextClient = Host.Connect())
        {
            NextClient.Send(Sample.CreateRequest(Sample.CompilationId + 1, Sample.CodeBase));
            _ = NextClient.ReadUntilReady();
            Result = NextClient.ReadResult();
        }

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(IsClosed, Is.True);
        Assert.That(WaitTime, Is.GreaterThan(ShortTransferPlatform.TransferTimeout / 2));
        Assert.That(IsVerifyCalled, Is.False);
        Assert.That(Result, Is.EqualTo(Sample.Verified(Sample.CompilationId + 1)));
    }

    // The data arrives slowly, over more than the inactivity timeout: receiving it is activity, so a request sent afterwards is still read.
    [Test]
    public void TestSlowRequestDelaysExit()
    {
        const long SlowId = 1;
        const long LateId = 2;
        const int PartCount = 8;

        byte[] Request = Sample.CreateRequest(SlowId, Sample.CodeBase);
        int PartSize = (Request.Length - Constants.RequestHeaderSize + PartCount - 1) / PartCount;
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id), pipeCount: 2, threadCount: 1);
        using TestClient LateClient = Host.Connect(1);
        VerificationResult SlowResult;

        using (TestClient SlowClient = Host.Connect(0))
        {
            SlowClient.Send(Request[..Constants.RequestHeaderSize]);

            for (int Offset = Constants.RequestHeaderSize; Offset < Request.Length; Offset += PartSize)
            {
                Thread.Sleep(SlowTransferDelay);
                SlowClient.Send(Request[Offset..Math.Min(Offset + PartSize, Request.Length)]);
            }

            _ = SlowClient.ReadUntilReady();
            SlowResult = SlowClient.ReadResult();
        }

        LateClient.Send(Sample.CreateRequest(LateId, Sample.CodeBase));
        Notification LateReceived = LateClient.ReadNotification();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(SlowResult, Is.EqualTo(Sample.Verified(SlowId)));
        Assert.That(LateReceived, Is.EqualTo(Notification.Received));
    }

    // The client reads a result larger than the pipe slowly, over more than the inactivity timeout: sending it is activity, so a request sent afterwards is still read.
    [Test]
    public void TestSlowResultReaderDelaysExit()
    {
        const long SlowId = 1;
        const long LateId = 2;

        VerificationResult LargeResult = CreateLargeResult(SlowId);
        int Remaining = DataExchange.GetNotificationBytes(Notification.Ready).Length + DataExchange.GetVerificationResultBytes(LargeResult, truncate: false).Length;
        using ServerHost Host = new((id, codeBase, heartbeat, token) => id == SlowId ? LargeResult : Sample.Verified(id), pipeCount: 2, threadCount: 1);
        using TestClient LateClient = Host.Connect(1);
        Notification SlowReceived;

        using (TestClient SlowClient = Host.Connect(0))
        {
            SlowClient.Send(Sample.CreateRequest(SlowId, Sample.CodeBase));
            SlowReceived = SlowClient.ReadNotification();

            while (Remaining > 0)
            {
                Thread.Sleep(SlowTransferDelay * 2);
                byte[] Bytes = SlowClient.ReadOnce();

                if (Bytes.Length == 0)
                    break;

                Remaining -= Bytes.Length;
            }
        }

        LateClient.Send(Sample.CreateRequest(LateId, Sample.CodeBase));
        Notification LateReceived = LateClient.ReadNotification();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(SlowReceived, Is.EqualTo(Notification.Received));
        Assert.That(Remaining, Is.Zero);
        Assert.That(LateReceived, Is.EqualTo(Notification.Received));
    }

    // A length between one and two pipe sizes makes the buffer grow once: it grows to the exact length, and the bytes that follow the data are not read.
    [Test]
    public void TestReadDataExactLength()
    {
        byte[] Data = new byte[Constants.PipeSize * 3 / 2];

        for (int i = 0; i < Data.Length; i++)
            Data[i] = (byte)(i % 251);

        using MemoryStream Stream = new([.. Data, 1, 2, 3]);
        CompilerServer Server = new(new CompilerSettings(), (id, codeBase, heartbeat, token) => Sample.Verified(id), ServerPlatform.Default);

        byte[] Read = Server.ReadData(Stream, Data.Length);

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Read, Is.EqualTo(Data));
        Assert.That(Stream.Position, Is.EqualTo(Data.Length));
    }

    // The first write, the notification with the beginning of the frame, fills the buffer of the pipe exactly. The rest is written in parts of the size of the pipe.
    [Test]
    public void TestWriteResultParts()
    {
        const int LastLength = 14;

        int[] ExpectedLengthList = [Constants.PipeSize, Constants.PipeSize, LastLength];
        byte[] Frame = new byte[(Constants.PipeSize * 2) + 10];

        for (int i = 0; i < Frame.Length; i++)
            Frame[i] = (byte)(i % 251);

        byte[] ExpectedBytes = [.. DataExchange.GetNotificationBytes(Notification.Ready), .. Frame];
        using PartRecordingStream Stream = new();
        CompilerServer Server = new(new CompilerSettings(), (id, codeBase, heartbeat, token) => Sample.Verified(id), ServerPlatform.Default);

        Server.WriteResult(Stream, Frame);

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Stream.WriteLengthList, Is.EqualTo(ExpectedLengthList));
        Assert.That(Stream.ToArray(), Is.EqualTo(ExpectedBytes));
    }

    // The first client doesn't read its result, which doesn't fit in the pipe: the only compilation thread gives up after the transfer timeout, and serves the second client.
    [Test]
    public void TestClientDoesNotReadResult()
    {
        const long IdleId = 1;
        const long NextId = 2;

        using ServerHost Host = new(
            (id, codeBase, heartbeat, token) => id == IdleId ? CreateLargeResult(id) : Sample.Verified(id),
            pipeCount: 2,
            threadCount: 1,
            platform: ShortTransferPlatform);
        using TestClient IdleClient = Host.Connect(0);
        using TestClient NextClient = Host.Connect(1);

        IdleClient.Send(Sample.CreateRequest(IdleId, Sample.CodeBase));
        Notification Received = IdleClient.ReadNotification();
        Stopwatch Elapsed = Stopwatch.StartNew();
        NextClient.Send(Sample.CreateRequest(NextId, Sample.CodeBase));
        _ = NextClient.ReadUntilReady();
        TimeSpan WaitTime = Elapsed.Elapsed;
        VerificationResult Result = NextClient.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Received, Is.EqualTo(Notification.Received));
        Assert.That(WaitTime, Is.GreaterThan(ShortTransferPlatform.TransferTimeout / 2));
        Assert.That(Result, Is.EqualTo(Sample.Verified(NextId)));
    }

    // The client is already reading when the result is sent: with two writes, this read would return the notification alone.
    [Test]
    public void TestReadyAndResultInSingleWrite()
    {
        using ServerHost Host = new((id, codeBase, heartbeat, token) =>
        {
            Thread.Sleep(500);
            return Sample.Verified(id);
        });
        using TestClient Client = Host.Connect();

        Client.Send(Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase));
        Notification Received = Client.ReadNotification();
        byte[] Bytes = Client.ReadOnce();
        byte[] ReadyBytes = DataExchange.GetNotificationBytes(Notification.Ready);
        byte[] Frame = DataExchange.GetVerificationResultBytes(Sample.Verified(Sample.CompilationId), truncate: true);

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Received, Is.EqualTo(Notification.Received));
        Assert.That(Bytes, Is.EqualTo([.. ReadyBytes, .. Frame]));
    }

    [Test]
    public void TestSummary()
    {
        string TriggerFilePath = Path.Combine(Path.GetTempPath(), $"CawdCompilerTest-{Guid.NewGuid():N}.txt");
        CodeBase CodeBase = Sample.CodeBase with { TriggerFilePath = TriggerFilePath };
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id));

        try
        {
            bool IsWrittenBeforeDisconnect;

            using (TestClient Client = Host.Connect())
            {
                Client.Send(Sample.CreateRequest(Sample.CompilationId, CodeBase));
                _ = Client.ReadUntilReady();
                _ = Client.ReadResult();
                Thread.Sleep(500);
                IsWrittenBeforeDisconnect = File.Exists(TriggerFilePath);
            }

            bool IsParsed = TryReadSummary(TriggerFilePath, out long CompilationId, out DateTime Timestamp);

            using IDisposable Scope = Assert.EnterMultipleScope();
            Assert.That(IsWrittenBeforeDisconnect, Is.False);
            Assert.That(IsParsed, Is.True);
            Assert.That(CompilationId, Is.EqualTo(Sample.CompilationId));
            Assert.That(DateTime.UtcNow - Timestamp, Is.LessThan(Sample.WaitTimeout));
        }
        finally
        {
            File.Delete(TriggerFilePath);
        }
    }

    [Test]
    public void TestSummaryWriteError()
    {
        string TriggerFilePath = Path.Combine(Path.GetTempPath(), $"CawdCompilerTest-{Guid.NewGuid():N}", "Missing", "Trigger.txt");
        CodeBase CodeBase = Sample.CodeBase with { TriggerFilePath = TriggerFilePath };
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id));
        VerificationResult Result;

        using (TestClient Client = Host.Connect())
        {
            Client.Send(Sample.CreateRequest(Sample.CompilationId, CodeBase));
            _ = Client.ReadUntilReady();
            Result = Client.ReadResult();
        }

        // The error occurs after the client disconnects: the next client is served on the same pipe.
        using TestClient NextClient = Host.Connect();
        NextClient.Send(Sample.CreateRequest(Sample.CompilationId + 1, Sample.CodeBase));
        _ = NextClient.ReadUntilReady();
        VerificationResult NextResult = NextClient.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Result, Is.EqualTo(Sample.Verified(Sample.CompilationId)));
        Assert.That(NextResult, Is.EqualTo(Sample.Verified(Sample.CompilationId + 1)));
    }

    // The main loop has stopped, so an error that reaches the loop of the compilation thread makes the thread exit without disconnecting the client. The pipes are not closed either while the other verification runs.
    [Test]
    public void TestSummaryWriteErrorAfterMainLoopStopped()
    {
        const long SilentId = 1;
        const long SummaryId = 2;

        string TriggerFilePath = Path.Combine(Path.GetTempPath(), $"CawdCompilerTest-{Guid.NewGuid():N}", "Missing", "Trigger.txt");
        CodeBase CodeBase = Sample.CodeBase with { TriggerFilePath = TriggerFilePath };
        using ManualResetEventSlim Gate = new();
        using ServerHost Host = new(
            (id, codeBase, heartbeat, token) =>
            {
                if (id == SilentId)
                    _ = Gate.Wait(Sample.WaitTimeout, token);

                return Sample.Verified(id);
            },
            pipeCount: 2,
            threadCount: 2);
        using TestClient SilentClient = Host.Connect(0);
        using TestClient SummaryClient = Host.Connect(1);

        SilentClient.Send(Sample.CreateRequest(SilentId, Sample.CodeBase));
        Notification Received = SilentClient.ReadNotification();
        SummaryClient.Send(Sample.CreateRequest(SummaryId, CodeBase));
        _ = SummaryClient.ReadUntilReady();
        VerificationResult Result = SummaryClient.ReadResult();
        bool IsClosed = SummaryClient.IsClosedByCompiler();
        Gate.Set();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Received, Is.EqualTo(Notification.Received));
        Assert.That(Result, Is.EqualTo(Sample.Verified(SummaryId)));
        Assert.That(IsClosed, Is.True);
    }

    [Test]
    public void TestDataAfterResultIsDiscarded()
    {
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id));

        using (TestClient Client = Host.Connect())
        {
            Client.Send(Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase));
            _ = Client.ReadUntilReady();
            _ = Client.ReadResult();
            Client.Send(Sample.CreateRequest(Sample.CompilationId + 1, Sample.CodeBase));
        }

        // The extra data is not read as a request: the next client is served on the same pipe.
        using TestClient NextClient = Host.Connect();
        NextClient.Send(Sample.CreateRequest(Sample.CompilationId + 2, Sample.CodeBase));
        _ = NextClient.ReadUntilReady();
        VerificationResult Result = NextClient.ReadResult();

        Assert.That(Result, Is.EqualTo(Sample.Verified(Sample.CompilationId + 2)));
    }

    [Test]
    public void TestClientDisconnectCancelsVerification()
    {
        using ManualResetEventSlim CancelledEvent = new();
        using ServerHost Host = new((id, codeBase, heartbeat, token) =>
        {
            Stopwatch Elapsed = Stopwatch.StartNew();

            while (!token.IsCancellationRequested && Elapsed.Elapsed < Sample.WaitTimeout)
            {
                heartbeat();
                Thread.Sleep(50);
            }

            if (token.IsCancellationRequested)
                CancelledEvent.Set();

            token.ThrowIfCancellationRequested();
            return Sample.Verified(id);
        });

        using (TestClient Client = Host.Connect())
        {
            Client.Send(Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase));
            _ = Client.ReadNotification();
        }

        bool IsCancelled = CancelledEvent.Wait(Sample.WaitTimeout);

        // The pipe is reconnected after the cancellation.
        using TestClient NextClient = Host.Connect();
        NextClient.Send(Sample.CreateRequest(Sample.CompilationId + 1, Sample.CodeBase));
        Notification Received = NextClient.ReadNotification();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(IsCancelled, Is.True);
        Assert.That(Received, Is.EqualTo(Notification.Received));
    }

    [Test]
    public void TestVerifyThrows()
    {
        using ServerHost Host = new((id, codeBase, heartbeat, token) => throw new InvalidOperationException("Engine failure."));
        using TestClient Client = Host.Connect();

        Client.Send(Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase));
        Notification First = Client.ReadNotification();
        bool IsClosed = Client.IsClosedByCompiler();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(First, Is.EqualTo(Notification.Received));
        Assert.That(IsClosed, Is.True);
    }

    // The verification reports no activity, so the compiler requests to exit before Verify throws: the thread exits instead of reconnecting the pipe.
    [Test]
    public void TestVerifyThrowsAfterExitRequested()
    {
        using ServerHost Host = new(
            (id, codeBase, heartbeat, token) =>
            {
                Thread.Sleep(TimeSpan.FromSeconds(5));
                throw new InvalidOperationException("Engine failure.");
            },
            timeout: 3);
        using TestClient Client = Host.Connect();

        Client.Send(Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase));
        Notification First = Client.ReadNotification();
        ExitCode Code = Host.WaitForExit();
        bool IsClosed = Client.IsClosedByCompiler();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(First, Is.EqualTo(Notification.Received));
        Assert.That(Code, Is.EqualTo(ExitCode.Success));
        Assert.That(IsClosed, Is.True);
    }

    [Test]
    public void TestClientDoesNotDisconnect()
    {
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id));
        using TestClient Client = Host.Connect();

        Client.Send(Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase));
        _ = Client.ReadUntilReady();
        _ = Client.ReadResult();
        Stopwatch Elapsed = Stopwatch.StartNew();
        bool IsClosed = Client.IsClosedByCompiler();
        TimeSpan WaitTime = Elapsed.Elapsed;

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(IsClosed, Is.True);
        Assert.That(WaitTime, Is.GreaterThan(CompilerServer.DisconnectTimeout / 2));
    }

    // The main loop has stopped, so it no longer reconnects pipes, and the pipes are not closed while a verification runs: the compilation thread must disconnect the client itself.
    [Test]
    public void TestClientIsDisconnectedAfterMainLoopStopped()
    {
        const long SilentId = 1;
        const long IdleId = 2;

        using ManualResetEventSlim Gate = new();
        using ServerHost Host = new(
            (id, codeBase, heartbeat, token) =>
            {
                if (id == SilentId)
                    _ = Gate.Wait(Sample.WaitTimeout, token);

                return Sample.Verified(id);
            },
            pipeCount: 2,
            threadCount: 2);
        using TestClient SilentClient = Host.Connect(0);
        using TestClient IdleClient = Host.Connect(1);

        SilentClient.Send(Sample.CreateRequest(SilentId, Sample.CodeBase));
        Notification Received = SilentClient.ReadNotification();
        IdleClient.Send(Sample.CreateRequest(IdleId, Sample.CodeBase));
        _ = IdleClient.ReadUntilReady();
        VerificationResult IdleResult = IdleClient.ReadResult();
        bool IsClosed = IdleClient.IsClosedByCompiler();
        Gate.Set();
        _ = SilentClient.ReadUntilReady();
        VerificationResult SilentResult = SilentClient.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Received, Is.EqualTo(Notification.Received));
        Assert.That(IdleResult, Is.EqualTo(Sample.Verified(IdleId)));
        Assert.That(IsClosed, Is.True);
        Assert.That(SilentResult, Is.EqualTo(Sample.Verified(SilentId)));
    }

    [Test]
    public void TestInvalidLength()
    {
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id));
        using TestClient Client = Host.Connect();

        Client.Send(BitConverter.GetBytes(-1));
        bool IsClosed = Client.IsClosedByCompiler();

        Assert.That(IsClosed, Is.True);
    }

    [Test]
    public void TestIncompleteRequest()
    {
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id));
        byte[] Request = Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase);

        using (TestClient Client = Host.Connect())
            Client.Send(Request.AsSpan(0, Request.Length / 2).ToArray());

        using TestClient NextClient = Host.Connect();
        NextClient.Send(Sample.CreateRequest(Sample.CompilationId + 1, Sample.CodeBase));
        Notification Received = NextClient.ReadNotification();
        _ = NextClient.ReadUntilReady();
        VerificationResult Result = NextClient.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Received, Is.EqualTo(Notification.Received));
        Assert.That(Result, Is.EqualTo(Sample.Verified(Sample.CompilationId + 1)));
    }

    [Test]
    public void TestRequestInSeveralWrites()
    {
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id));
        byte[] Request = Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase);
        using TestClient Client = Host.Connect();

        Client.Send(Request.AsSpan(0, 2).ToArray());
        Thread.Sleep(200);
        Client.Send(Request.AsSpan(2, 10).ToArray());
        Thread.Sleep(200);
        Client.Send(Request.AsSpan(12).ToArray());
        _ = Client.ReadUntilReady();
        VerificationResult Result = Client.ReadResult();

        Assert.That(Result, Is.EqualTo(Sample.Verified(Sample.CompilationId)));
    }

    [Test]
    public void TestReplacedRequest()
    {
        const long BlockingId = 1;
        const long ReplacedId = 2;

        int CreationCount = 0;
        ServerPlatform Platform = ServerPlatform.Default with
        {
            CreatePipeServer = name =>
            {
                _ = Interlocked.Increment(ref CreationCount);
                return ClientPipe.CreateServer(name);
            },
        };
        using ManualResetEventSlim Gate = new();
        using ServerHost Host = new(
            (id, codeBase, heartbeat, token) =>
            {
                while (id == BlockingId && !Gate.Wait(100, token))
                    heartbeat();

                return Sample.Verified(id);
            },
            pipeCount: 3,
            threadCount: 1,
            platform: Platform);
        using TestClient ReplacedClient = Host.Connect(1);
        using TestClient NewClient = Host.Connect(2);
        Notification BlockingReceived;
        bool IsReplacedClosed;
        VerificationResult BlockingResult;

        // The only compilation thread is busy with the first request while the two others arrive. The first client disconnects once it has its result, so that the thread doesn't wait for it.
        using (TestClient BlockingClient = Host.Connect(0))
        {
            BlockingClient.Send(Sample.CreateRequest(BlockingId, Sample.CodeBase));
            BlockingReceived = BlockingClient.ReadNotification();
            ReplacedClient.Send(Sample.CreateRequest(ReplacedId, Sample.CodeBase));
            Thread.Sleep(500);
            NewClient.Send(Sample.CreateRequest(ReplacedId, Sample.CodeBase));
            IsReplacedClosed = ReplacedClient.IsClosedByCompiler();
            Gate.Set();

            _ = BlockingClient.ReadUntilReady();
            BlockingResult = BlockingClient.ReadResult();
        }

        Notification NewReceived = NewClient.ReadNotification();
        _ = NewClient.ReadUntilReady();
        VerificationResult NewResult = NewClient.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(BlockingReceived, Is.EqualTo(Notification.Received));
        Assert.That(IsReplacedClosed, Is.True);
        Assert.That(BlockingResult, Is.EqualTo(Sample.Verified(BlockingId)));
        Assert.That(NewReceived, Is.EqualTo(Notification.Received));
        Assert.That(NewResult, Is.EqualTo(Sample.Verified(ReplacedId)));
        Assert.That(Volatile.Read(ref CreationCount), Is.EqualTo(3));
    }

    [Test]
    public void TestConcurrentRequests()
    {
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id), pipeCount: 4, threadCount: 2);
        using TestClient FirstClient = Host.Connect(0);
        using TestClient SecondClient = Host.Connect(3);

        FirstClient.Send(Sample.CreateRequest(1, Sample.CodeBase));
        SecondClient.Send(Sample.CreateRequest(2, Sample.CodeBase));
        _ = FirstClient.ReadUntilReady();
        VerificationResult FirstResult = FirstClient.ReadResult();
        _ = SecondClient.ReadUntilReady();
        VerificationResult SecondResult = SecondClient.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(FirstResult, Is.EqualTo(Sample.Verified(1)));
        Assert.That(SecondResult, Is.EqualTo(Sample.Verified(2)));
    }

    // The threads wake up at about the same time, so several of them usually try to grab the same request.
    [Test]
    public void TestManyThreadsVerifyOnce()
    {
        int VerifyCount = 0;
        using ServerHost Host = new(
            (id, codeBase, heartbeat, token) =>
            {
                _ = Interlocked.Increment(ref VerifyCount);
                return Sample.Verified(id);
            },
            threadCount: 64);

        for (int i = 0; i < 5; i++)
        {
            using TestClient Client = Host.Connect();
            Client.Send(Sample.CreateRequest(Sample.CompilationId + i, Sample.CodeBase));
            _ = Client.ReadUntilReady();
            _ = Client.ReadResult();
        }

        Assert.That(VerifyCount, Is.EqualTo(5));
    }

    // Each thread waits, before it removes the request, until the other has seen the same request: one of them always finds it already removed.
    [Test]
    public void TestRequestGrabbedByAnotherThread()
    {
        int MeetingCount = 0;
        int VerifyCount = 0;

        using Barrier Meeting = new(2);
        ServerPlatform Platform = ServerPlatform.Default with
        {
            ChooseRequestIndex = p =>
            {
                if (Meeting.SignalAndWait(Sample.WaitTimeout))
                    _ = Interlocked.Increment(ref MeetingCount);

                return 0;
            },
        };
        using ServerHost Host = new(
            (id, codeBase, heartbeat, token) =>
            {
                _ = Interlocked.Increment(ref VerifyCount);
                return Sample.Verified(id);
            },
            threadCount: 2,
            platform: Platform);

        VerificationResult Result;

        using (TestClient Client = Host.Connect())
        {
            Client.Send(Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase));
            _ = Client.ReadUntilReady();
            Result = Client.ReadResult();
        }

        ExitCode Code = Host.WaitForExit();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Result, Is.EqualTo(Sample.Verified(Sample.CompilationId)));
        Assert.That(MeetingCount, Is.EqualTo(2));
        Assert.That(VerifyCount, Is.EqualTo(1));
        Assert.That(Code, Is.EqualTo(ExitCode.Success));
    }

    [Test]
    public void TestInactivity()
    {
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id), timeout: 1);

        ExitCode Code = Host.WaitForExit();

        Assert.That(Code, Is.EqualTo(ExitCode.Success));
    }

    // The heartbeats of a running verification are activity: the main loop is still running after the first deadline, so a request sent then is read.
    [Test]
    public void TestActivityDelaysExit()
    {
        const long ActiveId = 1;
        const long LateId = 2;

        using ManualResetEventSlim Gate = new();
        using ServerHost Host = new(
            (id, codeBase, heartbeat, token) =>
            {
                while (id == ActiveId && !Gate.Wait(100, token))
                    heartbeat();

                return Sample.Verified(id);
            },
            pipeCount: 2,
            threadCount: 1,
            timeout: 3);
        using TestClient LateClient = Host.Connect(1);
        VerificationResult ActiveResult;

        using (TestClient ActiveClient = Host.Connect(0))
        {
            ActiveClient.Send(Sample.CreateRequest(ActiveId, Sample.CodeBase));
            _ = ActiveClient.ReadNotification();
            Thread.Sleep(TimeSpan.FromSeconds(6));
            LateClient.Send(Sample.CreateRequest(LateId, Sample.CodeBase));
            Gate.Set();

            _ = ActiveClient.ReadUntilReady();
            ActiveResult = ActiveClient.ReadResult();
        }

        Notification LateReceived = LateClient.ReadNotification();
        _ = LateClient.ReadUntilReady();
        VerificationResult LateResult = LateClient.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(ActiveResult, Is.EqualTo(Sample.Verified(ActiveId)));
        Assert.That(LateReceived, Is.EqualTo(Notification.Received));
        Assert.That(LateResult, Is.EqualTo(Sample.Verified(LateId)));
    }

    [Test]
    public void TestCannotCreatePipe()
    {
        string PipeName = $"CawdCompilerTest-{Guid.NewGuid():N}";
        using NamedPipeServerStream ExistingPipe = new($"{PipeName}-#0", PipeDirection.InOut, maxNumberOfServerInstances: 1);
        CompilerSettings Settings = new() { PipeCount = 2, ThreadCount = 1, Timeout = 1 };
        CompilerServer Server = new(Settings, (id, codeBase, heartbeat, token) => Sample.Verified(id), ServerPlatform.Default with { GetPipeName = p => $"{PipeName}-#{p}" });

        ExitCode Code = Server.Run();

        Assert.That(Code, Is.EqualTo(ExitCode.CannotCreatePipe));
    }

    // Disconnecting discards what the client has not read, so the compiler must wait for a client that reads late.
    [Test]
    public void TestRejectedWithSlowClient()
    {
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id));
        using TestClient Client = Host.Connect();

        Client.Send(Sample.CreateRequest(BufferBlock.Default with { MajorVersion = 2, CompilationId = Sample.CompilationId }));
        Thread.Sleep(500);
        Notification Rejected = Client.ReadNotification();

        Assert.That(Rejected, Is.EqualTo(Notification.Rejected));
    }

    [Test]
    public void TestClientWritesSeveralTimesAfterResult()
    {
        byte[] ExtraData = [0];
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id));
        using TestClient Client = Host.Connect();

        Client.Send(Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase));
        _ = Client.ReadUntilReady();
        _ = Client.ReadResult();
        Client.Send(ExtraData);
        Thread.Sleep(500);

        Assert.That(() => Client.Send(ExtraData), Throws.Nothing);
    }

    [Test]
    public void TestNoCancellationWhileClientIsConnected()
    {
        bool IsCancelled = true;
        using ServerHost Host = new(
            (id, codeBase, heartbeat, token) =>
            {
                Thread.Sleep(BusyNotifier.Interval * 2.5);
                IsCancelled = token.IsCancellationRequested;
                return Sample.Verified(id);
            },
            timeout: 5);
        using TestClient Client = Host.Connect();

        Client.Send(Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase));
        _ = Client.ReadUntilReady();
        VerificationResult Result = Client.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(IsCancelled, Is.False);
        Assert.That(Result, Is.EqualTo(Sample.Verified(Sample.CompilationId)));
    }

    // The only compilation thread is busy with a silent verification when the timeout of that verification expires. The request waiting for the thread counts as activity, so the compiler stays alive to handle it.
    [Test]
    public void TestWaitingRequestDelaysExit()
    {
        const long BlockingId = 1;
        const long WaitingId = 2;

        using ManualResetEventSlim Gate = new();
        using ServerHost Host = new(
            (id, codeBase, heartbeat, token) =>
            {
                if (id == BlockingId)
                    _ = Gate.Wait(Sample.WaitTimeout, token);

                return Sample.Verified(id);
            },
            pipeCount: 2,
            threadCount: 1,
            timeout: 7);
        using TestClient WaitingClient = Host.Connect(1);
        VerificationResult BlockingResult;

        using (TestClient BlockingClient = Host.Connect(0))
        {
            BlockingClient.Send(Sample.CreateRequest(BlockingId, Sample.CodeBase));
            _ = BlockingClient.ReadNotification();
            Thread.Sleep(TimeSpan.FromSeconds(4));
            WaitingClient.Send(Sample.CreateRequest(WaitingId, Sample.CodeBase));
            Thread.Sleep(TimeSpan.FromSeconds(5));
            Gate.Set();

            _ = BlockingClient.ReadUntilReady();
            BlockingResult = BlockingClient.ReadResult();
        }

        Notification Received = WaitingClient.ReadNotification();
        _ = WaitingClient.ReadUntilReady();
        VerificationResult WaitingResult = WaitingClient.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(BlockingResult, Is.EqualTo(Sample.Verified(BlockingId)));
        Assert.That(Received, Is.EqualTo(Notification.Received));
        Assert.That(WaitingResult, Is.EqualTo(Sample.Verified(WaitingId)));
    }

    // A request that waited for the only compilation thread restarts the timeout when the thread starts on it, so a request sent after the first deadline is still read.
    [Test]
    public void TestReceivedRequestDelaysExit()
    {
        const long BlockingId = 1;
        const long WaitingId = 2;
        const long LateId = 3;

        TimeSpan LateDelay = TimeSpan.FromSeconds(9);
        using ManualResetEventSlim BlockingGate = new();
        using ManualResetEventSlim WaitingGate = new();
        using ServerHost Host = new(
            (id, codeBase, heartbeat, token) =>
            {
                if (id == BlockingId)
                    _ = BlockingGate.Wait(Sample.WaitTimeout, token);
                else if (id == WaitingId)
                    _ = WaitingGate.Wait(Sample.WaitTimeout, token);

                return Sample.Verified(id);
            },
            pipeCount: 3,
            threadCount: 1,
            timeout: 7);
        using TestClient LateClient = Host.Connect(2);
        Notification WaitingReceived;
        VerificationResult WaitingResult;

        using (TestClient WaitingClient = Host.Connect(1))
        {
            Stopwatch SinceWaitingRequest;

            using (TestClient BlockingClient = Host.Connect(0))
            {
                BlockingClient.Send(Sample.CreateRequest(BlockingId, Sample.CodeBase));
                _ = BlockingClient.ReadNotification();
                SinceWaitingRequest = Stopwatch.StartNew();
                WaitingClient.Send(Sample.CreateRequest(WaitingId, Sample.CodeBase));
                Thread.Sleep(TimeSpan.FromSeconds(4));
                BlockingGate.Set();

                _ = BlockingClient.ReadUntilReady();
                _ = BlockingClient.ReadResult();
            }

            WaitingReceived = WaitingClient.ReadNotification();
            _ = SpinWait.SpinUntil(() => SinceWaitingRequest.Elapsed >= LateDelay, Sample.WaitTimeout);
            LateClient.Send(Sample.CreateRequest(LateId, Sample.CodeBase));
            WaitingGate.Set();

            _ = WaitingClient.ReadUntilReady();
            WaitingResult = WaitingClient.ReadResult();
        }

        Notification LateReceived = LateClient.ReadNotification();
        _ = LateClient.ReadUntilReady();
        VerificationResult LateResult = LateClient.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(WaitingReceived, Is.EqualTo(Notification.Received));
        Assert.That(WaitingResult, Is.EqualTo(Sample.Verified(WaitingId)));
        Assert.That(LateReceived, Is.EqualTo(Notification.Received));
        Assert.That(LateResult, Is.EqualTo(Sample.Verified(LateId)));
    }

    // A verification without heartbeat is not activity: the main loop stops at the timeout, so a request sent later is never read.
    [Test]
    public void TestSilentVerificationDoesNotDelayExit()
    {
        using ManualResetEventSlim Gate = new();
        using ServerHost Host = new(
            (id, codeBase, heartbeat, token) =>
            {
                _ = Gate.Wait(Sample.WaitTimeout, token);
                return Sample.Verified(id);
            },
            pipeCount: 2,
            threadCount: 2,
            timeout: 3);
        using TestClient LateClient = Host.Connect(1);
        Notification Received;
        VerificationResult Result;

        using (TestClient Client = Host.Connect(0))
        {
            Client.Send(Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase));
            Received = Client.ReadNotification();
            Thread.Sleep(TimeSpan.FromSeconds(6));
            LateClient.Send(Sample.CreateRequest(Sample.CompilationId + 1, Sample.CodeBase));
            Thread.Sleep(500);
            Gate.Set();

            _ = Client.ReadUntilReady();
            Result = Client.ReadResult();
        }

        bool IsClosed = LateClient.IsClosedByCompiler();
        ExitCode Code = Host.WaitForExit();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Received, Is.EqualTo(Notification.Received));
        Assert.That(Result, Is.EqualTo(Sample.Verified(Sample.CompilationId)));
        Assert.That(IsClosed, Is.True);
        Assert.That(Code, Is.EqualTo(ExitCode.Success));
    }

    [Test]
    public void TestVerificationWaitsForPendingBusy()
    {
        using ManualResetEventSlim Gate = new();
        using ControlledStream BusyStream = new();
        CompilerServer Server = new(
            new CompilerSettings(),
            (id, codeBase, heartbeat, token) =>
            {
                heartbeat();
                _ = Gate.Wait(Sample.WaitTimeout, token);
                return Sample.Verified(id);
            },
            ServerPlatform.Default);

        Task<VerificationResult> VerificationTask = Task.Run(() => Server.RunVerification(BusyStream, Sample.CompilationId, Sample.CodeBase));
        bool IsWriteStarted = SpinWait.SpinUntil(() => BusyStream.WriteCount > 0, Sample.WaitTimeout);
        Gate.Set();
        bool IsFinishedEarly = VerificationTask.Wait(500);
        BusyStream.CompleteWrite();
        VerificationResult Result = VerificationTask.GetAwaiter().GetResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(IsWriteStarted, Is.True);
        Assert.That(IsFinishedEarly, Is.False);
        Assert.That(Result, Is.EqualTo(Sample.Verified(Sample.CompilationId)));
    }

    [Test]
    public void TestThreadNames()
    {
        string[] ExpectedNameList = ["Compilation #0", "Compilation #1"];
        List<string?> NameList = [];
        ServerPlatform Platform = ServerPlatform.Default with
        {
            StartThread = p =>
            {
                NameList.Add(p.Name);
                p.Start();
            },
        };
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id), threadCount: 2, timeout: 1, platform: Platform);

        _ = Host.WaitForExit();

        Assert.That(NameList, Is.EqualTo(ExpectedNameList));
    }

    // The thread is not started, so that the server stops immediately.
    [Test]
    public void TestThreadsAreBackground()
    {
        bool IsBackground = false;
        ServerPlatform Platform = ServerPlatform.Default with
        {
            StartThread = p =>
            {
                IsBackground = p.IsBackground;
                throw new ThreadStateException();
            },
        };
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id), platform: Platform);

        _ = Host.WaitForExit();

        Assert.That(IsBackground, Is.True);
    }

    // Without its owner entry, the pipe makes InspectPipes throw outside the handlers of each pipe, on every loop until the entry is back.
    [Test]
    public void TestMainLoopDiscardsException()
    {
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id));
        string PipeName = Host.GetPipeName(0);

        bool IsPipeCreated = SpinWait.SpinUntil(() => Host.Server.OwnerTable.ContainsKey(PipeName), Sample.WaitTimeout);
        bool IsRemoved = Host.Server.OwnerTable.TryRemove(PipeName, out PipeOwner Owner);
        Thread.Sleep(CompilerServer.LoopDelay * 4);
        Host.Server.OwnerTable[PipeName] = Owner;

        using TestClient Client = Host.Connect();
        Client.Send(Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase));
        _ = Client.ReadUntilReady();
        VerificationResult Result = Client.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(IsPipeCreated, Is.True);
        Assert.That(IsRemoved, Is.True);
        Assert.That(Result, Is.EqualTo(Sample.Verified(Sample.CompilationId)));
    }

    // A result whose frame is several times larger than the pipe.
    private static VerificationResult CreateLargeResult(long compilationId)
        => VerificationResult.Empty with
        {
            CompilationId = compilationId,
            Status = VerificationStatus.Failed,
            Message = new string('x', Constants.PipeSize * 3),
        };

    // A code base whose request is several times larger than the pipe.
    private static CodeBase CreateLargeCodeBase()
        => Sample.CodeBase with
        {
            Projects = [ProjectData.Empty with { AssemblyName = "Test", SourceFiles = [SourceFile.Empty with { FilePath = "Large.cs", Text = new string('x', Constants.PipeSize * 3) }] }],
        };

    // The summary is written after the result, so the file can appear a little after the client has read it.
    private static bool TryReadSummary(string path, out long compilationId, out DateTime timestamp)
    {
        Stopwatch Elapsed = Stopwatch.StartNew();

        while (Elapsed.Elapsed < Sample.WaitTimeout)
        {
            try
            {
                if (File.Exists(path) && Summary.TryParseSummary(File.ReadAllText(path), out compilationId, out timestamp))
                    return true;
            }
            catch (IOException)
            {
                // The file is being written.
            }

            Thread.Sleep(50);
        }

        compilationId = 0;
        timestamp = DateTime.MinValue;
        return false;
    }
}
