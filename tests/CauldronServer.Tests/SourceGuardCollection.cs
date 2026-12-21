using Xunit;

namespace CauldronServer.Tests;

/// <summary>
/// SourceGuard keeps its wrong-password counts in static fields shared by the whole test process, and the RCON
/// listener and the signed HTTP routes both count into it. Every test class that reaches it (the guard's own tests,
/// the RCON and HTTP lockout tests, and every class that runs the live RCON listener or the live HTTP service) is in
/// this one collection, which runs alone: one class can no longer pass or fail on another's counts or uploads, and a
/// flaky security test can no longer hide a real failure.
/// </summary>
[CollectionDefinition("SourceGuard", DisableParallelization = true)]
public sealed class SourceGuardCollection
{
}
