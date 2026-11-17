namespace CSharpV.Cawd.Compiler.Test;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using CSharpV.Cawd.Interface;

internal static class Sample
{
    public const long CompilationId = 1234;

    public static TimeSpan WaitTimeout { get; } = TimeSpan.FromSeconds(20);

    public static CodeBase CodeBase { get; } = CodeBase.Empty with { Projects = [ProjectData.Empty with { AssemblyName = "Test" }] };

    public static byte[] CreateRequest(long compilationId, CodeBase codeBase)
        => CreateRequest(BufferBlock.Default with { CompilationId = compilationId, Data = Serializer.SerializeCodeBase(codeBase) });

    public static byte[] CreateRequest(BufferBlock block)
        => DataExchange.GetBufferBlockBytes(block);

    public static VerificationResult Verified(long compilationId)
        => VerificationResult.Empty with { CompilationId = compilationId, Status = VerificationStatus.Verified };

    // An object of another type with the name of the compiler mutex makes its creation fail. The name is internal to the CAWD interface.
    public static EventWaitHandle CreateMutexNameConflict()
    {
        PropertyInfo? BaseNameProperty = typeof(CompilerLifeCycle).GetProperty("MutexBaseName", BindingFlags.NonPublic | BindingFlags.Static);
        string BaseName = BaseNameProperty?.GetValue(null) as string ?? throw new InvalidOperationException("The name of the compiler mutex is not found.");
        return new EventWaitHandle(initialState: false, EventResetMode.ManualReset, $@"Global\{BaseName}");
    }

    public static string Lines(params IEnumerable<string> lines)
        => string.Concat(lines.Select(p => $"{p}{Environment.NewLine}"));
}
