namespace CSharpV.Cawd.Compiler;

using System;
using System.IO.Pipes;
using System.Threading;
using CSharpV.Cawd.Interface;

/// <summary>
/// The operations of the system that the compiler server uses to create its pipes and start its threads.
/// </summary>
internal sealed record ServerPlatform
{
    #region Init
    /// <summary>
    /// Gets the operations of the system, with the pipe names of the CAWD interface.
    /// </summary>
    public static ServerPlatform Default { get; } = new();
    #endregion

    #region Properties
    /// <summary>
    /// Gets the method that gives the name of a client pipe from its index. The default is <see cref="PipeFormat.GetPipeName"/>.
    /// </summary>
    public Func<int, string> GetPipeName { get; init; } = PipeFormat.GetPipeName;

    /// <summary>
    /// Gets the method that creates the server end of a client pipe from its name. The default is <see cref="ClientPipe.CreateServer"/>.
    /// </summary>
    public Func<string, NamedPipeServerStream> CreatePipeServer { get; init; } = ClientPipe.CreateServer;

    /// <summary>
    /// Gets the method that starts a compilation thread. The default is <see cref="Thread.Start()"/>.
    /// </summary>
    public Action<Thread> StartThread { get; init; } = p => p.Start();
    #endregion
}
