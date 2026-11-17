namespace CSharpV.Cawd.Compiler.Test;

using System;
using System.Threading;
using System.Threading.Tasks;

// Runs a compiler server with pipe names of its own, so that tests don't use the pipes of a real compiler.
internal sealed class ServerHost : IDisposable
{
    #region Init
    public ServerHost(VerifyHandler verify, int pipeCount = 1, int threadCount = 1, int timeout = 2, ServerPlatform? platform = null)
    {
        BaseName = $"CawdCompilerTest-{Guid.NewGuid():N}";
        CompilerSettings Settings = new() { PipeCount = pipeCount, ThreadCount = threadCount, Timeout = timeout };
        ServerPlatform Platform = (platform ?? ServerPlatform.Default) with { GetPipeName = GetPipeName };
        Server = new(Settings, verify, Platform);
        RunTask = Task.Factory.StartNew(Server.Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }
    #endregion

    #region Properties
    public CompilerServer Server { get; }
    #endregion

    public string GetPipeName(int pipeIndex)
        => $"{BaseName}-#{pipeIndex}";

    public TestClient Connect(int pipeIndex = 0)
        => new(GetPipeName(pipeIndex));

    public ExitCode WaitForExit()
        => RunTask.Wait(Sample.WaitTimeout) ? RunTask.Result : throw new TimeoutException("The server didn't stop.");

    public void Dispose()
        => _ = RunTask.Wait(Sample.WaitTimeout);

    private readonly string BaseName;
    private readonly Task<ExitCode> RunTask;
}
