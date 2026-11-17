namespace CSharpV.Cawd.Compiler;

/// <summary>
/// Defines the exit codes of the application.
/// </summary>
internal enum ExitCode
{
    /// <summary>
    /// No error occurred: the compiler stopped after it was inactive for some time, another instance is running, or the information was displayed.
    /// </summary>
    Success = 0,

    /// <summary>
    /// The command line is invalid, as reported by the <c>McMaster.Extensions.CommandLineUtils</c> package.
    /// </summary>
    InvalidCommandLine = 1,

    /// <summary>
    /// The compiler is unable to create the mutex, start a compilation thread, or is otherwise unable to get ready.
    /// </summary>
    CannotStart = 2,

    /// <summary>
    /// The compiler is unable to create one of the client pipes.
    /// </summary>
    CannotCreatePipe = 3,
}
