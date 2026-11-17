namespace CSharpV.Cawd.Compiler;

/// <summary>
/// Defines the owner of a client pipe.
/// </summary>
internal enum PipeOwner
{
    /// <summary>
    /// The main thread waits for a client to connect, and reads its request.
    /// </summary>
    Main,

    /// <summary>
    /// The pipe holds a request, waiting for a compilation thread or being handled by one.
    /// </summary>
    Compilation,

    /// <summary>
    /// The pipe is disconnected, and the main thread reconnects it.
    /// </summary>
    None,
}
