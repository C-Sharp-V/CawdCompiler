namespace CSharpV.Cawd.Compiler.Test;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

// A memory stream that records the length of each asynchronous write.
internal sealed class PartRecordingStream : MemoryStream
{
    #region Properties
    public List<int> WriteLengthList { get; } = [];
    #endregion

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        WriteLengthList.Add(buffer.Length);
        return base.WriteAsync(buffer, cancellationToken);
    }
}
