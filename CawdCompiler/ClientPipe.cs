namespace CSharpV.Cawd.Compiler;

using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Pipes;
using System.Threading.Tasks;
using CSharpV.Cawd.Interface;

/// <summary>
/// A client pipe of the compiler, with the state of the connection and of the request being read.
/// </summary>
/// <remarks>
/// The pipe is used by one thread at a time, the one that owns it: the main thread while it connects and reads, a compilation thread while it handles the request.
/// </remarks>
[DebuggerDisplay("{Name,nq}")]
internal sealed class ClientPipe : IDisposable
{
    #region Init
    /// <summary>
    /// Initializes a new instance of the <see cref="ClientPipe"/> class, and starts waiting for a client.
    /// </summary>
    /// <param name="name">The name of the pipe.</param>
    /// <param name="createServer">The method that creates the server end of the pipe from its name, when the instance is created and when the pipe is created again after a failure.</param>
    /// <exception cref="IOException">The pipe cannot be created, for example because another instance has the same name.</exception>
    /// <exception cref="UnauthorizedAccessException">The user is not allowed to create the pipe.</exception>
    public ClientPipe(string name, Func<string, NamedPipeServerStream> createServer)
    {
        Name = name;
        CreateServerHandler = createServer;
        Stream = createServer(name);
        ConnectionTask = Stream.WaitForConnectionAsync();
    }
    #endregion

    #region Properties
    /// <summary>
    /// Gets the name of the pipe.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the stream of the pipe.
    /// </summary>
    public NamedPipeServerStream Stream { get; private set; }
    #endregion

    /// <summary>
    /// Reads the request of the client without waiting, and returns the complete frame once all its bytes have been read.
    /// </summary>
    /// <param name="frame">The complete frame of the request, length included, when the method returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> if a complete frame has been read; <see langword="false"/> if the client is not connected yet, or the frame is not complete yet.</returns>
    /// <exception cref="EndOfStreamException">The client disconnected before the frame was complete.</exception>
    /// <exception cref="InvalidDataException">The length of the frame is invalid.</exception>
    /// <exception cref="IOException">The pipe cannot be read.</exception>
    /// <exception cref="ObjectDisposedException">The pipe could not be created again after a failure.</exception>
    public bool TryReadFrame([NotNullWhen(true)] out byte[]? frame)
    {
        frame = null;

        if (!ConnectionTask.IsCompleted)
            return false;

        ConnectionTask.GetAwaiter().GetResult();

        while (true)
        {
            ReadTask ??= StartRead();

            if (!ReadTask.IsCompleted)
                return false;

            int Count = ReadTask.GetAwaiter().GetResult();
            ReadTask = null;

            if (Count == 0)
                throw new EndOfStreamException("The client disconnected before the request was complete.");

            Offset += Count;

            if (TryCompleteFrame(out frame))
                return true;
        }
    }

    /// <summary>
    /// Disconnects the client, ignoring errors.
    /// </summary>
    public void Disconnect()
    {
        try
        {
            // IsConnected is false once the client has left, but the pipe must still be disconnected to be reused.
            Stream.Disconnect();
        }
        catch (Exception args) when (args is not OutOfMemoryException)
        {
            // The pipe is reconnected or created again by the main thread.
        }
    }

    /// <summary>
    /// Disconnects the client if it is still connected, and starts waiting for a new client. If this fails, the pipe is created again with the same name.
    /// </summary>
    /// <exception cref="IOException">The pipe cannot be created again, for example because another instance has the same name.</exception>
    /// <exception cref="UnauthorizedAccessException">The user is not allowed to create the pipe again.</exception>
    public void Reconnect()
    {
        ResetRead();

        try
        {
            Disconnect();
            ConnectionTask = Stream.WaitForConnectionAsync();
        }
        catch (Exception args) when (args is not OutOfMemoryException)
        {
            Stream.Dispose();
            Stream = CreateServerHandler(Name);
            ConnectionTask = Stream.WaitForConnectionAsync();
        }
    }

    /// <inheritdoc/>
    public void Dispose()
        => Stream.Dispose();

    /// <summary>
    /// Creates the server end of a client pipe: current user only, one-to-one, bidirectional, asynchronous, with buffers of <see cref="Constants.PipeSize"/> bytes.
    /// </summary>
    /// <param name="name">The name of the pipe.</param>
    /// <returns>The server end of the pipe.</returns>
    /// <exception cref="IOException">The pipe cannot be created, for example because another instance has the same name.</exception>
    /// <exception cref="UnauthorizedAccessException">The user is not allowed to create the pipe.</exception>
    public static NamedPipeServerStream CreateServer(string name)
        => new(name,
               PipeDirection.InOut,
               maxNumberOfServerInstances: 1,
               PipeTransmissionMode.Byte,
               PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
               Constants.PipeSize,
               Constants.PipeSize);

    // The length is read alone first, so that the bytes of the content are read into the frame that is allocated once the length is known.
    private Task<int> StartRead()
        => Frame is null
            ? Stream.ReadAsync(Header.AsMemory(Offset)).AsTask()
            : Stream.ReadAsync(Frame.AsMemory(Offset)).AsTask();

    private bool TryCompleteFrame([NotNullWhen(true)] out byte[]? frame)
    {
        frame = null;

        if (Frame is null)
        {
            if (Offset < Constants.FrameHeaderSize)
                return false;

            if (!DataExchange.TryGetFrameLength(Header, isRequest: true, out int Length))
                throw new InvalidDataException("The length of the request is invalid.");

            Frame = new byte[Constants.FrameHeaderSize + Length];
            Header.CopyTo(Frame, 0);
        }

        if (Offset < Frame.Length)
            return false;

        frame = Frame;
        ResetRead();
        return true;
    }

    private void ResetRead()
    {
        ReadTask = null;
        Frame = null;
        Offset = 0;
    }

    private readonly byte[] Header = new byte[Constants.FrameHeaderSize];
    private readonly Func<string, NamedPipeServerStream> CreateServerHandler;
    private Task ConnectionTask;
    private Task<int>? ReadTask;
    private byte[]? Frame;
    private int Offset;
}
