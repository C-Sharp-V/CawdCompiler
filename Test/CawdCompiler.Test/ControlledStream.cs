namespace CSharpV.Cawd.Compiler.Test;

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

// A stream whose asynchronous writes complete only when the test completes them.
internal sealed class ControlledStream : Stream
{
    #region Properties
    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public int WriteCount { get; private set; }
    #endregion

    public void CompleteWrite()
        => PendingWrite.SetResult();

    public void FailWrite()
        => PendingWrite.SetException(new IOException("The pipe is broken."));

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        PendingWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
        WriteCount++;
        return new(PendingWrite.Task);
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count)
        => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin)
        => throw new NotSupportedException();

    public override void SetLength(long value)
        => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count)
        => throw new NotSupportedException();

    private TaskCompletionSource PendingWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
}
