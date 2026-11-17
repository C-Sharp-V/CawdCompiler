namespace CSharpV.Cawd.Compiler;

using System;
using CSharpV.Cawd.Interface;

/// <summary>
/// The effective settings of the compiler, once the command line has been processed.
/// </summary>
internal sealed record CompilerSettings
{
    #region Properties
    /// <summary>
    /// Gets the default number of compilation threads, which depends on the computer capabilities.
    /// </summary>
    public static int DefaultThreadCount { get; } = Math.Max(1, Environment.ProcessorCount / 2);

    /// <summary>
    /// Gets the number of client pipes. The default is <see cref="Constants.DefaultPipeCount"/>.
    /// </summary>
    public int PipeCount { get; init; } = Constants.DefaultPipeCount;

    /// <summary>
    /// Gets the number of compilation threads. The default is <see cref="DefaultThreadCount"/>.
    /// </summary>
    public int ThreadCount { get; init; } = DefaultThreadCount;

    /// <summary>
    /// Gets the number of seconds of inactivity before the compiler exits. The default is 180.
    /// </summary>
    public int Timeout { get; init; } = 180;
    #endregion
}
