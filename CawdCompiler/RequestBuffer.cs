namespace CSharpV.Cawd.Compiler;

using CSharpV.Cawd.Interface;

/// <summary>
/// A request read from a client pipe, waiting for a compilation thread.
/// </summary>
/// <param name="Pipe">The pipe that was read, which receives the notifications and the result.</param>
/// <param name="Block">The request, obtained from the complete frame read.</param>
internal sealed record RequestBuffer(ClientPipe Pipe, BufferBlock Block);
