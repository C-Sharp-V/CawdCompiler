namespace CSharpV.Cawd.Compiler;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

/// <summary>
/// The server part of the compiler: the client pipes, the main thread that reads requests and checks for inactivity, and the compilation threads.
/// </summary>
/// <param name="settings">The effective settings of the compiler.</param>
/// <param name="verify">The method that verifies a code base.</param>
/// <param name="platform">The operations of the system that create the pipes and start the threads.</param>
internal sealed partial class CompilerServer(CompilerSettings settings, VerifyHandler verify, ServerPlatform platform)
{
    /// <summary>
    /// The delay at the beginning of each loop of the main thread and of the compilation threads.
    /// </summary>
    public static readonly TimeSpan LoopDelay = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// The maximum time a compilation thread waits for a client to disconnect, after it has written the notification or the result.
    /// </summary>
    public static readonly TimeSpan DisconnectTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Gets the owner of each pipe, by pipe name.
    /// </summary>
    internal ConcurrentDictionary<string, PipeOwner> OwnerTable { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Runs the compiler until it is inactive for the time given in the settings.
    /// </summary>
    /// <returns><see cref="ExitCode.Success"/> once the compiler has stopped for inactivity; <see cref="ExitCode.CannotCreatePipe"/> or <see cref="ExitCode.CannotStart"/> if it could not get ready.</returns>
    public ExitCode Run()
    {
        if (!TryCreatePipes())
            return ExitCode.CannotCreatePipe;

        try
        {
            if (!TryStartThreads())
            {
                ExitRequested = true;
                JoinThreads();
                return ExitCode.CannotStart;
            }

            RunMainLoop();
            JoinThreads();
            return ExitCode.Success;
        }
        finally
        {
            DisposePipes();
        }
    }

    // Pipes are created in reverse order, so that a client that can open -#0 knows that the others exist.
    private bool TryCreatePipes()
    {
        try
        {
            for (int i = settings.PipeCount - 1; i >= 0; i--)
            {
                ClientPipe Pipe = new(platform.GetPipeName(i), platform.CreatePipeServer);
                PipeList.Add(Pipe);
                OwnerTable[Pipe.Name] = PipeOwner.Main;
            }

            return true;
        }
        catch (Exception args) when (args is not OutOfMemoryException)
        {
            DisposePipes();
            return false;
        }
    }

    // The runtime reports a thread that the system cannot create with OutOfMemoryException, which therefore means the compiler cannot start, not that memory is exhausted.
    private bool TryStartThreads()
    {
        try
        {
            for (int i = 0; i < settings.ThreadCount; i++)
            {
                Thread CompilationThread = new(RunCompilationThread) { IsBackground = true, Name = $"Compilation #{i}" };
                platform.StartThread(CompilationThread);
                ThreadList.Add(CompilationThread);
            }

            return true;
        }
        catch (Exception args) when (args is OutOfMemoryException or ThreadStateException)
        {
            return false;
        }
    }

    private void JoinThreads()
    {
        foreach (Thread CompilationThread in ThreadList)
            CompilationThread.Join();
    }

    private void DisposePipes()
    {
        foreach (ClientPipe Pipe in PipeList)
            Pipe.Dispose();

        PipeList.Clear();
    }

    private readonly List<ClientPipe> PipeList = [];
    private readonly List<Thread> ThreadList = [];
    private readonly ConcurrentDictionary<long, RequestBuffer> RequestTable = new();
    private volatile bool ExitRequested;
    private volatile bool ThreadBusy;
}
