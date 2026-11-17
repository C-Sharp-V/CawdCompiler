namespace CSharpV.Cawd.Compiler.Test;

using System;
using System.Threading;
using CSharpV.Cawd.Interface;
using NUnit.Framework;

// These tests use the mutex of the real compiler: they assume that no compiler is running for the current user.
[TestFixture]
[NonParallelizable]
internal sealed class CommandLineTests
{
    [TestCase("--pipe-count=abc")]
    [TestCase("--thread-count=x")]
    [TestCase("--timeout=1.5")]
    [TestCase("--unknown")]
    public void TestInvalidCommandLine(string argument)
    {
        using TestConsole Console = new();

        int Code = Program.Run(Console, [argument, "--info"]);

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Code, Is.EqualTo((int)ExitCode.InvalidCommandLine));
        Assert.That(Console.ErrorText, Is.Not.Empty);
        Assert.That(Console.OutText, Is.Empty);
    }

    [Test]
    public void TestDefaultInfo()
    {
        using TestConsole Console = new();

        int Code = Program.Run(Console, ["--info"]);

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Code, Is.EqualTo((int)ExitCode.Success));
        Assert.That(Console.OutText, Is.EqualTo(Sample.Lines(
            $"              Number of pipes: {Constants.DefaultPipeCount}",
            $"Number of compilation threads: {CompilerSettings.DefaultThreadCount}",
            "           Inactivity timeout: 180 second(s)",
            "  Another instance is running: No")));
        Assert.That(Console.ErrorText, Is.Empty);
    }

    [Test]
    public void TestDefaultThreadCount()
    {
        int ExpectedCount = Math.Max(1, Environment.ProcessorCount / 2);

        Assert.That(CompilerSettings.DefaultThreadCount, Is.EqualTo(ExpectedCount));
    }

    [Test]
    public void TestGivenInfo()
    {
        using TestConsole Console = new();

        int Code = Program.Run(Console, ["--pipe-count=5", "--thread-count", "3", "--timeout=16384", "--info"]);

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Code, Is.EqualTo((int)ExitCode.Success));
        Assert.That(Console.OutText, Is.EqualTo(Sample.Lines(
            "              Number of pipes: 5",
            "Number of compilation threads: 3",
            "           Inactivity timeout: 16384 second(s)",
            "  Another instance is running: No")));
        Assert.That(Console.ErrorText, Is.Empty);
    }

    [Test]
    public void TestMaximumInfo()
    {
        using TestConsole Console = new();

        int Code = Program.Run(Console, ["--pipe-count=16384", "--thread-count=16384", "--timeout=2147483647", "--info"]);

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Code, Is.EqualTo((int)ExitCode.Success));
        Assert.That(Console.OutText, Is.EqualTo(Sample.Lines(
            "              Number of pipes: 16384",
            "Number of compilation threads: 16384",
            "           Inactivity timeout: 2147483647 second(s)",
            "  Another instance is running: No")));
        Assert.That(Console.ErrorText, Is.Empty);
    }

    [TestCase("0", "-1", "0")]
    [TestCase("16385", "16385", "-5")]
    public void TestValuesOutOfRange(string pipeCount, string threadCount, string timeout)
    {
        using TestConsole Console = new();

        int Code = Program.Run(Console, [$"--pipe-count={pipeCount}", $"--thread-count={threadCount}", $"--timeout={timeout}", "--info"]);

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Code, Is.EqualTo((int)ExitCode.Success));
        Assert.That(Console.ErrorText, Is.EqualTo(Sample.Lines(
            $"Warning: the value of --pipe-count must be between 1 and 16384, {pipeCount} is ignored and the default {Constants.DefaultPipeCount} is used.",
            $"Warning: the value of --thread-count must be between 1 and 16384, {threadCount} is ignored and the default {CompilerSettings.DefaultThreadCount} is used.",
            $"Warning: the value of --timeout must be at least 1, {timeout} is ignored and the default 180 is used.")));
        Assert.That(Console.OutText, Is.EqualTo(Sample.Lines(
            $"              Number of pipes: {Constants.DefaultPipeCount}",
            $"Number of compilation threads: {CompilerSettings.DefaultThreadCount}",
            "           Inactivity timeout: 180 second(s)",
            "  Another instance is running: No")));
    }

    [Test]
    public void TestInfoWithAnotherInstance()
    {
        using TestConsole Console = new();
        using Mutex OtherInstance = CompilerLifeCycle.CreateCompilerMutex(out bool CreatedNew);
        Assume.That(CreatedNew, Is.True);

        int Code = Program.Run(Console, ["--info"]);
        OtherInstance.ReleaseMutex();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Code, Is.EqualTo((int)ExitCode.Success));
        Assert.That(Console.OutText, Does.EndWith(Sample.Lines("  Another instance is running: Yes")));
    }

    [Test]
    public void TestLaunchWithAnotherInstance()
    {
        using TestConsole Console = new();
        using Mutex OtherInstance = CompilerLifeCycle.CreateCompilerMutex(out bool CreatedNew);
        Assume.That(CreatedNew, Is.True);

        int Code = Program.Run(Console, []);
        OtherInstance.ReleaseMutex();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Code, Is.EqualTo((int)ExitCode.Success));
        Assert.That(Console.OutText, Is.Empty);
        Assert.That(Console.ErrorText, Is.Empty);
    }

    [Test]
    public void TestInfoWithMutexFailure()
    {
        using TestConsole Console = new();
        using EventWaitHandle Conflict = Sample.CreateMutexNameConflict();

        int Code = Program.Run(Console, ["--info"]);

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Code, Is.EqualTo((int)ExitCode.CannotStart));
        Assert.That(Console.OutText, Is.Empty);
    }

    [Test]
    public void TestLaunchWithMutexFailure()
    {
        using TestConsole Console = new();
        using EventWaitHandle Conflict = Sample.CreateMutexNameConflict();

        int Code = Program.Run(Console, []);

        Assert.That(Code, Is.EqualTo((int)ExitCode.CannotStart));
    }

    [Test]
    public void TestMain()
    {
        int Code = Program.Main(["--info"]);

        Assert.That(Code, Is.EqualTo((int)ExitCode.Success));
    }

    [Test]
    public void TestLaunchUntilInactive()
    {
        using TestConsole Console = new();

        int Code = Program.Run(Console, ["--pipe-count=1", "--thread-count=1", "--timeout=1"]);

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Code, Is.EqualTo((int)ExitCode.Success));
        Assert.That(CompilerLifeCycle.IsCompilerRunning(), Is.False);
    }
}
