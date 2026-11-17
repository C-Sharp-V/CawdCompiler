namespace CSharpV.Cawd.Compiler;

using System;
using System.Threading;
using CSharpV.Cawd.Interface;

/// <summary>
/// Represents the method that verifies a code base, such as <c>Verifier.Verify</c> of the CAWD engine.
/// </summary>
/// <param name="compilationId">The compilation ID copied to the result.</param>
/// <param name="codeBase">The code base to verify.</param>
/// <param name="heartbeat">The callback called regularly to signal that the verification is still running.</param>
/// <param name="cancellationToken">The token that cancels the verification.</param>
/// <returns>The result of the verification.</returns>
internal delegate VerificationResult VerifyHandler(long compilationId, CodeBase codeBase, Action heartbeat, CancellationToken cancellationToken);
