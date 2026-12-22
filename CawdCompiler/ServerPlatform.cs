namespace CSharpV.Cawd.Compiler;

using System;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Threading;
using CSharpV.Cawd.Interface;

/// <summary>
/// The operations of the system that the compiler server uses to create its pipes, start its threads and choose a request at random, and the time it waits for the transfers on its pipes.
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

    /// <summary>
    /// Gets the method that chooses the index of a request at random, from the number of requests. The default is <see cref="RandomNumberGenerator.GetInt32(int)"/>.
    /// </summary>
    public Func<int, int> ChooseRequestIndex { get; init; } = RandomNumberGenerator.GetInt32;

    /// <summary>
    /// Gets the maximum time a compilation thread waits for each part of the data of a request, or for the client to read each part of the result. The default is <see cref="Constants.TransferTimeout"/> seconds.
    /// </summary>
    public TimeSpan TransferTimeout { get; init; } = TimeSpan.FromSeconds(Constants.TransferTimeout);
    #endregion
}
