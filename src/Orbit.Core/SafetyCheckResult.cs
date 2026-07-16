namespace Orbit.Core;

public sealed class SafetyCheckResult
{
    public required bool Passed { get; init; }
    public required IReadOnlyList<string> FailureReasons { get; init; }

    public static SafetyCheckResult Pass() => new() { Passed = true, FailureReasons = [] };
    public static SafetyCheckResult Fail(params string[] reasons) => new() { Passed = false, FailureReasons = reasons };
}
