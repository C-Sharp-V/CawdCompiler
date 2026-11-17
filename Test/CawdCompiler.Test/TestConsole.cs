namespace CSharpV.Cawd.Compiler.Test;

using System;
using System.Globalization;
using System.IO;
using McMaster.Extensions.CommandLineUtils;

internal sealed class TestConsole : IConsole, IDisposable
{
    #region Properties
    public TextWriter Out => OutWriter;

    public TextWriter Error => ErrorWriter;

    public TextReader In => TextReader.Null;

    public bool IsInputRedirected => true;

    public bool IsOutputRedirected => true;

    public bool IsErrorRedirected => true;

    public ConsoleColor ForegroundColor { get; set; }

    public ConsoleColor BackgroundColor { get; set; }

    public string OutText => OutWriter.ToString();

    public string ErrorText => ErrorWriter.ToString();
    #endregion

    public event ConsoleCancelEventHandler? CancelKeyPress
    {
        add
        {
        }
        remove
        {
        }
    }

    public void ResetColor()
    {
    }

    public void Dispose()
    {
        OutWriter.Dispose();
        ErrorWriter.Dispose();
    }

    private readonly StringWriter OutWriter = new(CultureInfo.InvariantCulture);
    private readonly StringWriter ErrorWriter = new(CultureInfo.InvariantCulture);
}
