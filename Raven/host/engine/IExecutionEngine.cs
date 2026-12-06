namespace Xoeris.Raven.Engine;

public sealed record ExecutionRequest
{
    public required string ApkPath { get; init; }
    public string? EntryClass { get; init; }
    public string? DataDirectory { get; init; }
    public string? CacheDirectory { get; init; }
    public string? ShimsJarPath { get; init; }
    public string? NativeLibPath { get; init; }
    public string Mode { get; init; } = "headless"; // headless | window | ui-smoke
    public int TimeoutMs { get; init; } = 10_000;
    public bool StreamOutput { get; init; } = true;
}

public sealed record ExecutionResult
{
    public int ExitCode { get; init; }
    public required string PackageName { get; init; }
    public required string EntryClass { get; init; }
    public required string DataDirectory { get; init; }
    public required string TranslatedJarPath { get; init; }
    public required string StandardOutput { get; init; }
    public required string StandardError { get; init; }
    public TimeSpan TranslationTime { get; init; }
    public TimeSpan ExecutionTime { get; init; }
    public bool Succeeded => ExitCode == 0;
}

/// <summary>
/// Runtime-agnostic execution engine contract (ADR-001).
/// Allows swapping the provisional DEX-to-JVM backend for host ART without rewriting callers.
/// </summary>
public interface IExecutionEngine
{
    string Name { get; }
    Task<ExecutionResult> RunHeadlessAsync(ExecutionRequest request, CancellationToken ct = default);
}
