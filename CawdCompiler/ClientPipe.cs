namespace CSharpV.Cawd.Compiler;

using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Pipes;
using System.Threading.Tasks;
using CSharpV.Cawd.Interface;

/// <summary>
/// A client pipe of the compiler, with the state of the connection and of the header of the request being read.
/// </summary>
/// <remarks>
/// The pipe is used by one thread at a time, the one that owns it: the main thread while it connects and reads the header of the request, a compilation thread while it reads the data of the request and handles it.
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
    /// Reads the header of the request of the client without waiting, and decodes it once all its bytes have been read. The data that follows the header is not read.
    /// </summary>
    /// <param name="header">The header of the request, with an empty <see cref="BufferBlock.Data"/>, when the method returns <see langword="true"/>.</param>
    /// <param name="dataLength">The length of the data that follows the header when the method returns <see langword="true"/>; otherwise, 0.</param>
    /// <returns><see langword="true"/> if a complete header has been read; <see langword="false"/> if the client is not connected yet, or the header is not complete yet.</returns>
    /// <exception cref="EndOfStreamException">The client disconnected before the header was complete.</exception>
    /// <exception cref="InvalidDataException">The length of the request is invalid.</exception>
    /// <exception cref="IOException">The pipe cannot be read.</exception>
    /// <exception cref="ObjectDisposedException">The pipe could not be created again after a failure.</exception>
    public bool TryReadHeader([NotNullWhen(true)] out BufferBlock? header, out int dataLength)
    {
        header = null;
        dataLength = 0;

        if (!ConnectionTask.IsCompleted)
            return false;

        ConnectionTask.GetAwaiter().GetResult();

        while (true)
        {
            ReadTask ??= Stream.ReadAsync(Header.AsMemory(Offset)).AsTask();

            if (!ReadTask.IsCompleted)
                return false;

            int Count = ReadTask.GetAwaiter().GetResult();
            ReadTask = null;

            if (Count == 0)
                throw new EndOfStreamException("The client disconnected before the header of the request was complete.");

            Offset += Count;

            if (TryCompleteHeader(out header, out dataLength))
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

    // The length is checked as soon as its bytes are read, so that a client that sends an invalid length is not kept waiting for the rest of the header.
    private bool TryCompleteHeader([NotNullWhen(true)] out BufferBlock? header, out int dataLength)
    {
        header = null;
        dataLength = 0;

        if (Offset >= Constants.FrameHeaderSize && !DataExchange.TryGetFrameLength(Header, isRequest: true, out _))
            throw new InvalidDataException("The length of the request is invalid.");

        if (Offset < Constants.RequestHeaderSize)
            return false;

        bool IsValid = DataExchange.TryGetRequestHeader(Header, out BufferBlock Decoded, out dataLength);
        Debug.Assert(IsValid, "The length of the request has been checked.");

        header = Decoded;
        ResetRead();
        return true;
    }

    private void ResetRead()
    {
        ReadTask = null;
        Offset = 0;
    }

    private readonly byte[] Header = new byte[Constants.RequestHeaderSize];
    private readonly Func<string, NamedPipeServerStream> CreateServerHandler;
    private Task ConnectionTask;
    private Task<int>? ReadTask;
    private int Offset;
}
