namespace CSharpV.Cawd.Compiler;

using CSharpV.Cawd.Interface;
using McMaster.Extensions.CommandLineUtils;

/// <summary>
/// The CAWD compiler, a background process that verifies the code bases that its clients send through pipes.
/// </summary>
/// <remarks>
/// The application has no help option, so it doesn't use the default conventions of McMaster, which add one.
/// </remarks>
[Command(Name = "CawdCompiler", Description = "Verifies the code bases that the CAWD clients send, until it is inactive for some time.")]
internal partial class Program
{
    /// <summary>
    /// The maximum number of compilation threads.
    /// </summary>
    internal const int MaxThreadCount = 16384;

    #region Init
    /// <summary>
    /// Program entry point.
    /// </summary>
    /// <param name="arguments">Command-line arguments.</param>
    /// <returns>The exit code: zero if no error occurred; otherwise, the code of the error.</returns>
    public static int Main(string[] arguments) => Run(PhysicalConsole.Singleton, arguments);

    /// <summary>
    /// Runs the application with the specified console.
    /// </summary>
    /// <param name="console">The console that receives the output of the application.</param>
    /// <param name="arguments">Command-line arguments.</param>
    /// <returns>The exit code: zero if no error occurred; otherwise, the code of the error.</returns>
    internal static int Run(IConsole console, string[] arguments)
    {
        using CommandLineApplication<Program> Application = new(console);
        _ = Application.Conventions
            .UseAttributes()
            .UseOnExecuteMethodFromModel();

        // The options have no validation attribute: McMaster reports all the errors of the command line as parsing errors.
        try
        {
            return Application.Execute(arguments);
        }
        catch (CommandParsingException args)
        {
            console.Error.WriteLine(args.Message);
            return (int)ExitCode.InvalidCommandLine;
        }
    }
    #endregion

    #region Properties
    /// <summary>
    /// Gets the number of client pipes to open. The default is <see langword="null"/>, for <see cref="Constants.DefaultPipeCount"/>.
    /// </summary>
    [Option("--pipe-count <n>", CommandOptionType.SingleValue, Description = "The number of client pipes to open.")]
    public int? PipeCount { get; init; }

    /// <summary>
    /// Gets the number of compilation threads. The default is <see langword="null"/>, for <see cref="CompilerSettings.DefaultThreadCount"/>.
    /// </summary>
    [Option("--thread-count <n>", CommandOptionType.SingleValue, Description = "The number of threads that compile a code base.")]
    public int? ThreadCount { get; init; }

    /// <summary>
    /// Gets the number of seconds of inactivity before exiting. The default is <see langword="null"/>, for 180.
    /// </summary>
    [Option("--timeout <n>", CommandOptionType.SingleValue, Description = "The number of seconds of inactivity before exiting.")]
    public int? Timeout { get; init; }

    /// <summary>
    /// Gets a value indicating whether the compiler displays how it is initialized, then exits. The default is <see langword="false"/>.
    /// </summary>
    [Option("--info", CommandOptionType.NoValue, Description = "Displays how the compiler is initialized, then exits.")]
    public bool IsInfo { get; init; }
    #endregion
}
