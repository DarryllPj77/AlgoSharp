using System.Text.Json;
using AlgoSharp.Playground.Compilation;
using AlgoSharp.Tracing;

namespace AlgoSharp.Playground.Execution;

/// <summary>A benchmark input: parsed arguments (for checking results) and what the runner receives.</summary>
public sealed record BenchInput(string Label, JsonElement[] Parsed, IReadOnlyList<JsonElement> RunnerArgs);

/// <summary>Builds algorithm-race / scaling requests and validates the browser's (untrusted) answers.</summary>
public static class BenchExecution
{
    public const int RaceSamples = 7, ScalingSamples = 7;
    public const double SampleTargetMs = 20;
    public const long RaceMaxOps = 2_000_000, ScalingMaxOps = 5_000_000;
    public const double TimeBudgetMs = 15_000;

    public static BenchInput Input(PlaygroundProblem problem, string label, JsonElement[] parsed) => new(label, parsed, problem.RunnerArgs(parsed));

    public static BenchRequest Request(PlaygroundProblem problem, CompileResult yours, CompileResult reference, IReadOnlyList<BenchInput> inputs, long maxOps, int samples)
    {
        BenchSolution S(string label, CompileResult c) => new(label, Convert.ToBase64String(c.PlainAssembly!), Convert.ToBase64String(c.Assembly!),
            c.TypeName!, c.MethodName!, problem.Entry.DesignClass is null ? null : c.MethodName);
        return new([S("yours", yours), S("optimized", reference)],
            [.. inputs.Select(i => new TestCaseRequest(i.Label, i.RunnerArgs))], samples, SampleTargetMs, maxOps, TimeBudgetMs);
    }

    /// <summary>Validates the page's envelope (same shape as runs). Returns the response or a readable error.</summary>
    public static (BenchResponse? Response, string? Error) Interpret(string envelopeJson, BenchRequest request, int timeoutSeconds)
    {
        BrowserRunEnvelope? envelope;
        try { envelope = JsonSerializer.Deserialize<BrowserRunEnvelope>(envelopeJson, TraceJson.Options); }
        catch (JsonException) { return (null, "The browser returned an unreadable benchmark."); }
        switch (envelope?.Status)
        {
            case "ok": break;
            case "timeout": return (null, $"The measurement ran longer than {timeoutSeconds} s and was stopped. Try a smaller input size.");
            case "unsupported": return (null, "This browser can't run code: it needs Web Workers and WebAssembly support.");
            case "crashed": return (null, "The in-browser runner stopped unexpectedly (often a stack overflow from deep recursion at this input size).");
            default: return (null, $"The benchmark couldn't run: {envelope?.Error ?? "unknown error"}");
        }
        BenchResponse? response;
        try { response = envelope.Response is null ? null : JsonSerializer.Deserialize<BenchResponse>(envelope.Response, TraceJson.Options); }
        catch (JsonException) { return (null, "The browser returned an unreadable benchmark."); }
        if (response is null) return (null, "The browser returned no benchmark result.");
        if (!response.Ok) return (null, response.Error ?? "The benchmark failed.");
        bool valid = response.Solutions is { } sols && sols.Count == request.Solutions.Count
            && sols.All(s => s?.Cases is { } cs && cs.Count <= request.Cases.Count && cs.All(m => m is not null
                && Finite(m.MedianMs) && Finite(m.MinMs) && m.Samples is >= 0 and <= 100 && m.Iterations >= 0
                && (m.Ops ?? 0) >= 0 && (m.Ops ?? 0) <= request.MaxOps + 1 && (m.Conditions ?? 0) >= 0 && (m.Reads ?? 0) >= 0
                && (m.Case?.Length ?? 0) <= 256 && (m.ResultJson?.Length ?? 0) <= 512 * 1024
                && (m.ErrorMessage?.Length ?? 0) <= 4096 && (m.ErrorType?.Length ?? 0) <= 256 && (m.Skipped?.Length ?? 0) <= 512))
            && double.IsFinite(response.TimerResolutionMs) && (response.Runtime?.Length ?? 0) <= 256;
        return valid ? (response, null) : (null, "The browser returned a benchmark outside AlgoSharp's limits.");
    }

    private static bool Finite(double? x) => x is null || double.IsFinite(x.Value) && x.Value >= 0;
}

/// <summary>Theoretical growth shapes for drawing expected curves next to measured ones.</summary>
public enum Growth { Unknown, Constant, Log, Linear, LinearLog, Quadratic, Exponential }

public static class GrowthCurve
{
    /// <summary>Reads the dominant term of a Big-O string such as "O(n log n)", "O(n²) worst case" or "O(2^n)".</summary>
    public static Growth Parse(string? bigO)
    {
        if (string.IsNullOrWhiteSpace(bigO)) return Growth.Unknown;
        string s = bigO.ToLowerInvariant().Replace(" ", "");
        int at = s.IndexOf("o(", StringComparison.Ordinal);
        if (at < 0) return Growth.Unknown;
        int end = s.IndexOf(')', at);
        string inner = end > at ? s[(at + 2)..end] : s[(at + 2)..];
        if (inner.Contains("2^n") || inner.Contains("2ⁿ") || inner.Contains("φ^n") || inner.Contains("1.6")) return Growth.Exponential;
        if (inner.Contains("n²") || inner.Contains("n^2") || inner.Contains("n*n") || inner.Contains("m·n") || inner.Contains("m*n") || inner.Contains("n·m")) return Growth.Quadratic;
        if (inner.Contains("nlogn") || inner.Contains("nlog(n)")) return Growth.LinearLog;
        if (inner == "1") return Growth.Constant;
        if (inner.StartsWith("log")) return Growth.Log;
        if (inner.Contains('n') || inner.Contains('k')) return Growth.Linear;
        return Growth.Unknown;
    }

    public static double Value(Growth g, double n) => g switch
    {
        Growth.Constant => 1,
        Growth.Log => Math.Log2(Math.Max(2, n)),
        Growth.Linear => n,
        Growth.LinearLog => n * Math.Log2(Math.Max(2, n)),
        Growth.Quadratic => n * n,
        Growth.Exponential => Math.Pow(1.618, n), // Fibonacci-like recursion grows like φⁿ
        _ => double.NaN,
    };

    public static string Label(Growth g) => g switch
    {
        Growth.Constant => "O(1)", Growth.Log => "O(log n)", Growth.Linear => "O(n)", Growth.LinearLog => "O(n log n)",
        Growth.Quadratic => "O(n²)", Growth.Exponential => "O(2ⁿ)", _ => "?",
    };
}
