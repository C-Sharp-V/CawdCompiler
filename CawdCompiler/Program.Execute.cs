namespace CSharpV.Cawd.Compiler;

using System;
using System.IO;
using System.Threading;
using CSharpV.Cawd.Engine;
using CSharpV.Cawd.Interface;
using McMaster.Extensions.CommandLineUtils;

/// <content>
/// Contains the execution of the application.
/// </content>
internal partial class Program
{
    /// <summary>
    /// Executes the application after the command line has been parsed.
    /// </summary>
    /// <param name="console">The console that receives the output of the application.</param>
    /// <returns>The exit code: zero if no error occurred; otherwise, the code of the error.</returns>
    internal int OnExecute(IConsole console)
    {
        CompilerSettings Settings = GetSettings(console.Error);
        ExitCode Code = IsInfo ? DisplayInfo(console.Out, Settings) : Launch(Settings);
        return (int)Code;
    }

    private CompilerSettings GetSettings(TextWriter error)
    {
        CompilerSettings Default = new();

        return new CompilerSettings
        {
            PipeCount = GetValue(error, "--pipe-count", PipeCount, Default.PipeCount, Constants.MaxPipeCount),
            ThreadCount = GetValue(error, "--thread-count", ThreadCount, Default.ThreadCount, MaxThreadCount),
            Timeout = GetValue(error, "--timeout", Timeout, Default.Timeout, int.MaxValue),
        };
    }

    // A value out of range is ignored with a warning, keeping the default.
    private static int GetValue(TextWriter error, string option, int? value, int defaultValue, int maxValue)
    {
        if (value is not int Value)
            return defaultValue;

        if (Value >= 1 && Value <= maxValue)
            return Value;

        error.WriteLine(maxValue == int.MaxValue
            ? $"Warning: the value of {option} must be at least 1, {Value} is ignored and the default {defaultValue} is used."
            : $"Warning: the value of {option} must be between 1 and {maxValue}, {Value} is ignored and the default {defaultValue} is used.");

        return defaultValue;
    }

    private static ExitCode DisplayInfo(TextWriter output, CompilerSettings settings)
    {
        if (!TryCheckOtherInstance(out bool IsOtherInstanceRunning))
            return ExitCode.CannotStart;

        output.WriteLine($"              Number of pipes: {settings.PipeCount}");
        output.WriteLine($"Number of compilation threads: {settings.ThreadCount}");
        output.WriteLine($"           Inactivity timeout: {settings.Timeout} second(s)");
        output.WriteLine($"  Another instance is running: {(IsOtherInstanceRunning ? "Yes" : "No")}");

        return ExitCode.Success;
    }

    // The mutex is created only to know whether another instance is running, and released at once.
    private static bool TryCheckOtherInstance(out bool isRunning)
    {
        using Mutex? InstanceMutex = CreateMutex(out bool CreatedNew);
        isRunning = !CreatedNew;

        if (InstanceMutex is null)
            return false;

        // Stryker disable once Statement,Block : Only observable if another process waits on the mutex during this check.
        if (CreatedNew)
            InstanceMutex.ReleaseMutex();

        return true;
    }

    // The main thread keeps the mutex until the compiler stops, and releases it after the pipes are closed: only the thread that owns a mutex can release it.
    private static ExitCode Launch(CompilerSettings settings)
    {
        using Mutex? InstanceMutex = CreateMutex(out bool CreatedNew);

        if (InstanceMutex is null)
            return ExitCode.CannotStart;

        if (!CreatedNew)
            return ExitCode.Success;

        try
        {
            Verifier Engine = new(VerifierOptions.Empty);
            CompilerServer Server = new(settings, Engine.Verify, ServerPlatform.Default);
            return Server.Run();
        }
        finally
        {
            InstanceMutex.ReleaseMutex();
        }
    }

    private static Mutex? CreateMutex(out bool createdNew)
    {
        try
        {
            return CompilerLifeCycle.CreateCompilerMutex(out createdNew);
        }
        catch (Exception args) when (args is not OutOfMemoryException)
        {
            createdNew = false;
            return null;
        }
    }
}
