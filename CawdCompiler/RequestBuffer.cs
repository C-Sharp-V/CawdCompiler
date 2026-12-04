namespace CSharpV.Cawd.Compiler;

using CSharpV.Cawd.Interface;

/// <summary>
/// The header of a request read from a client pipe, waiting for a compilation thread that reads its data.
/// </summary>
/// <param name="Pipe">The pipe that was read, which receives the notifications and the result.</param>
/// <param name="Header">The header of the request: the version and the compilation ID, with an empty <see cref="BufferBlock.Data"/>.</param>
/// <param name="DataLength">The length of the data that follows the header in the pipe.</param>
internal sealed record RequestBuffer(ClientPipe Pipe, BufferBlock Header, int DataLength);
