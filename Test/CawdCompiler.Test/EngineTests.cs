namespace CSharpV.Cawd.Compiler.Test;

using System;
using CSharpV.Cawd.Engine;
using CSharpV.Cawd.Interface;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;

// These tests run a server with the real engine, and Dafny. They fail if the compiler is loaded with the stock Roslyn assemblies, which don't have the operators of C#V.
[TestFixture]
internal sealed class EngineTests
{
    [Test]
    public void TestImpliesOperator()
    {
        const string Source = """
            namespace Sample;

            public static class Logic
            {
                /// <postcondition condition="flag implies result &gt; 0"/>
                /// <nothrow/>
                public static int ToNumber(bool flag) => flag ? 1 : 0;

                /// <postcondition condition="result == (!a || b)"/>
                /// <nothrow/>
                public static bool Imply(bool a, bool b) => a implies b;
            }
            """;

        AssertVerifies(Source);
    }

    [Test]
    public void TestOldOperator()
    {
        const string Source = """
            namespace Sample;

            public class Counter
            {
                public int Total;

                /// <precondition condition="Total &lt; int.MaxValue" cref="System.ArgumentException"/>
                /// <postcondition condition="Total == old Total + 1"/>
                /// <nothrow/>
                public void Add()
                {
                    Total++;
                }
            }
            """;

        AssertVerifies(Source);
    }

    private static void AssertVerifies(string source)
    {
        Verifier Engine = new(VerifierOptions.Empty);
        using ServerHost Host = new(Engine.Verify);
        using TestClient Client = Host.Connect();

        Client.Send(Sample.CreateRequest(Sample.CompilationId, CreateCodeBase(source)));
        _ = Client.ReadUntilReady();
        VerificationResult Result = Client.ReadResult();

        using IDisposable Scope = Assert.EnterMultipleScope();
        Assert.That(Result.Diagnostics, Is.Empty);
        Assert.That(Result.Message, Is.Empty);
        Assert.That(Result.Status, Is.EqualTo(VerificationStatus.Verified));
    }

    private static CodeBase CreateCodeBase(string source)
    {
        ProjectData Project = new()
        {
            ProjectFilePath = @"C:\Sample\Sample.csproj",
            AssemblyName = "Sample",
            SourceFiles = [new SourceFile { FilePath = @"C:\Sample\Sample.cs", Text = source }],
            MetadataReferences = [new MetadataReferenceData { FilePath = typeof(object).Assembly.Location }],
            ParseOptions = new ParseOptionsData { LanguageVersion = LanguageVersion.Latest, DocumentationMode = DocumentationMode.Parse },
            CompilationOptions = new CompilationOptionsData { OutputKind = OutputKind.DynamicallyLinkedLibrary, NullableContextOptions = NullableContextOptions.Enable },
        };

        return new CodeBase { Projects = [Project] };
    }
}
