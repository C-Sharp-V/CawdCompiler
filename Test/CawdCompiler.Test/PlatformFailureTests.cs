namespace CSharpV.Cawd.Compiler.Test;

using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using CSharpV.Cawd.Interface;
using NUnit.Framework;

[TestFixture]
[Parallelizable(ParallelScope.Children)]
internal sealed class PlatformFailureTests
{
    // The first thread starts, the second can't: the started thread is stopped before the compiler exits.
    [TestCase(typeof(ThreadStateException))]
    [TestCase(typeof(OutOfMemoryException))]
    public void TestCannotStartThread(Type exceptionType)
    {
        int StartCount = 0;
        ServerPlatform Platform = ServerPlatform.Default with
        {
            StartThread = p =>
            {
                if (Interlocked.Increment(ref StartCount) > 1)
                    throw Activator.CreateInstance(exceptionType) as Exception ?? throw new InvalidOperationException("The exception cannot be created.");

                p.Start();
            },
        };
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id), threadCount: 2, platform: Platform);

        ExitCode Code = Host.WaitForExit();

        Assert.That(Code, Is.EqualTo(ExitCode.CannotStart));
    }

    // Run is called on the test thread so that the check comes right after it returns, before the started thread would have stopped by itself at the end of its first LoopDelay.
    [Test]
    public void TestCannotStartThreadWaitsForStartedThread()
    {
        string PipeName = $"CawdCompilerTest-{Guid.NewGuid():N}";
        Thread? StartedThread = null;
        ServerPlatform Platform = ServerPlatform.Default with
        {
            GetPipeName = p => $"{PipeName}-#{p}",
            StartThread = p =>
            {
                if (StartedThread is not null)
                    throw new ThreadStateException();

                p.Start();
                StartedThread = p;
            },
        };
        CompilerSettings Settings = new() { PipeCount = 1, ThreadCount = 2, Timeout = 1 };
        CompilerServer Server = new(Settings, (id, codeBase, heartbeat, token) => Sample.Verified(id), Platform);

        ExitCode Code = Server.Run();
        bool IsStopped = StartedThread is { IsAlive: false };

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Code, Is.EqualTo(ExitCode.CannotStart));
        Assert.That(IsStopped, Is.True);
    }

    // The handle of the first server end is closed, so waiting for a new client fails and the pipe is created again. The second and third creations fail, and the compiler keeps trying until the fourth succeeds.
    [Test]
    public void TestPipeCreatedAgainAfterFailure()
    {
        const int FailedCreationCount = 2;

        TaskCompletionSource<NamedPipeServerStream> FirstServerSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int CreationCount = 0;
        ServerPlatform Platform = ServerPlatform.Default with
        {
            CreatePipeServer = name =>
            {
                int Count = Interlocked.Increment(ref CreationCount);

                if (Count is > 1 and <= 1 + FailedCreationCount)
                    throw new IOException("All pipe instances are busy.");

                NamedPipeServerStream Server = ClientPipe.CreateServer(name);
                _ = FirstServerSource.TrySetResult(Server);
                return Server;
            },
        };
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id), timeout: 5, platform: Platform);

        using (TestClient BrokenClient = Host.Connect())
        {
            NamedPipeServerStream FirstServer = FirstServerSource.Task.Result;
            Assume.That(WaitForConnection(FirstServer), Is.True);
            FirstServer.SafePipeHandle.Dispose();
        }

        using TestClient Client = Host.Connect();
        Client.Send(Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase));
        _ = Client.ReadUntilReady();
        VerificationResult Result = Client.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Result, Is.EqualTo(Sample.Verified(Sample.CompilationId)));
        Assert.That(Volatile.Read(ref CreationCount), Is.EqualTo(2 + FailedCreationCount));
    }

    // The pipes are inspected from the last to the first, so the broken pipe -#1 comes before -#0 at each loop.
    [Test]
    public void TestPipeThatCannotBeCreatedAgainDoesNotBlockOthers()
    {
        TaskCompletionSource<NamedPipeServerStream> BrokenServerSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int FailureCount = 0;
        ServerPlatform Platform = ServerPlatform.Default with
        {
            CreatePipeServer = name =>
            {
                if (!name.EndsWith("-#1", StringComparison.Ordinal))
                    return ClientPipe.CreateServer(name);

                if (BrokenServerSource.Task.IsCompleted)
                {
                    _ = Interlocked.Increment(ref FailureCount);
                    throw new IOException("All pipe instances are busy.");
                }

                NamedPipeServerStream Server = ClientPipe.CreateServer(name);
                BrokenServerSource.SetResult(Server);
                return Server;
            },
        };
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id), pipeCount: 2, timeout: 5, platform: Platform);

        using (TestClient BrokenClient = Host.Connect(1))
        {
            NamedPipeServerStream BrokenServer = BrokenServerSource.Task.Result;
            Assume.That(WaitForConnection(BrokenServer), Is.True);
            BrokenServer.SafePipeHandle.Dispose();
        }

        bool HasFailed = SpinWait.SpinUntil(() => Volatile.Read(ref FailureCount) > 0, Sample.WaitTimeout);
        using TestClient Client = Host.Connect(0);
        Client.Send(Sample.CreateRequest(Sample.CompilationId, Sample.CodeBase));
        _ = Client.ReadUntilReady();
        VerificationResult Result = Client.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(HasFailed, Is.True);
        Assert.That(Result, Is.EqualTo(Sample.Verified(Sample.CompilationId)));
    }

    // A failing main loop runs at most once every LoopDelay. A slow machine can only lower the count, so the limit doesn't depend on timing. It is doubled because a sleep can end slightly early.
    [Test]
    public void TestFailingMainLoopWaitsBetweenRuns()
    {
        TaskCompletionSource<NamedPipeServerStream> FirstServerSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int FailureCount = 0;
        ServerPlatform Platform = ServerPlatform.Default with
        {
            CreatePipeServer = name =>
            {
                if (FirstServerSource.Task.IsCompleted)
                {
                    _ = Interlocked.Increment(ref FailureCount);
                    throw new IOException("All pipe instances are busy.");
                }

                NamedPipeServerStream Server = ClientPipe.CreateServer(name);
                FirstServerSource.SetResult(Server);
                return Server;
            },
        };
        using ServerHost Host = new((id, codeBase, heartbeat, token) => Sample.Verified(id), platform: Platform);

        using (TestClient BrokenClient = Host.Connect())
        {
            NamedPipeServerStream FirstServer = FirstServerSource.Task.Result;
            Assume.That(WaitForConnection(FirstServer), Is.True);
            FirstServer.SafePipeHandle.Dispose();
        }

        bool HasFailed = SpinWait.SpinUntil(() => Volatile.Read(ref FailureCount) > 0, Sample.WaitTimeout);
        int FirstCount = Volatile.Read(ref FailureCount);
        Stopwatch Elapsed = Stopwatch.StartNew();
        Thread.Sleep(TimeSpan.FromSeconds(1));
        int RunCount = Volatile.Read(ref FailureCount) - FirstCount;
        int MaximumCount = 2 * (int)Math.Ceiling(Elapsed.Elapsed / CompilerServer.LoopDelay);

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(HasFailed, Is.True);
        Assert.That(RunCount, Is.LessThanOrEqualTo(MaximumCount));
    }

    private static bool WaitForConnection(NamedPipeServerStream server)
    {
        Stopwatch Elapsed = Stopwatch.StartNew();

        while (!server.IsConnected && Elapsed.Elapsed < Sample.WaitTimeout)
            Thread.Sleep(10);

        return server.IsConnected;
    }
}
