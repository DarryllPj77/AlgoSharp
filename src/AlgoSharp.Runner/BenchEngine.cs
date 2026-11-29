using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;
using AlgoSharp.Tracing;

namespace AlgoSharp.Runner;

/// <summary>
/// Measures solutions on identical inputs, in the same sandbox the visualizer uses (the visitor's WebAssembly worker).
/// Per case and solution:
/// <list type="number">
/// <item>Count operations once with the instrumented build in count-only mode (exact, deterministic, capped).</item>
/// <item>If that finished within the cap: warm up the uninstrumented build, calibrate how many calls make one sample
/// comfortably longer than the timer's resolution, then take interleaved samples (A, B, A, B, ...) and report the
/// median time per call.</item>
/// </list>
/// Argument conversion and instance creation happen before the clock starts; compilation, runtime download, tracing
/// and animation are never inside the measured region.
/// </summary>
public static class BenchEngine
{
    private const int MaxIterations = 200_000;
    private const long PreparedCharsBudget = 4_000_000; // bounds the memory used by pre-built argument copies

    private sealed class Loaded
    {
        public required BenchSolution Spec;
        public required AssemblyLoadContext PlainContext, CountingContext;
        public required Func<Assembly, (Type Type, MethodInfo? Method, ConstructorInfo? Ctor, MethodInfo? DesignMethod)> Resolve;
        public (Type Type, MethodInfo? Method, ConstructorInfo? Ctor, MethodInfo? DesignMethod) Plain, Counting;
    }

    public static BenchResponse Execute(BenchRequest request)
    {
        if (request.Solutions.Count is < 1 or > 2 || request.Cases.Count is < 1 or > 10)
            return new(false, "A benchmark needs 1-2 solutions and 1-10 cases.", [], 0, Runtime());
        var clock = Stopwatch.StartNew();
        double resolution = TimerResolutionMs();
        var originalOut = Console.Out;
        Console.SetOut(TextWriter.Null); // printing is not part of the algorithm
        var loaded = new List<Loaded>();
        try
        {
            foreach (var s in request.Solutions)
            {
                var plainCtx = new AssemblyLoadContext("bench-plain-" + s.Label, isCollectible: true);
                var countCtx = new AssemblyLoadContext("bench-count-" + s.Label, isCollectible: true);
                var l = new Loaded
                {
                    Spec = s, PlainContext = plainCtx, CountingContext = countCtx,
                    Resolve = a => ResolveEntry(a, s, request.Cases[0].Args.Count),
                };
                l.Plain = l.Resolve(plainCtx.LoadFromStream(new MemoryStream(System.Convert.FromBase64String(s.PlainBase64))));
                l.Counting = l.Resolve(countCtx.LoadFromStream(new MemoryStream(System.Convert.FromBase64String(s.CountingBase64))));
                loaded.Add(l);
            }

            var results = loaded.ToDictionary(l => l, _ => new List<BenchMeasurement>());
            foreach (var testCase in request.Cases)
            {
                var counted = loaded.ToDictionary(l => l, l => Count(l, testCase, request.MaxOps));
                var timeable = loaded.Where(l => counted[l].Error is null && !counted[l].Limited).ToList();
                var timing = timeable.ToDictionary(l => l, _ => new List<double>());
                var iterations = new Dictionary<Loaded, long>();
                string? timingError = null;
                try
                {
                    foreach (var l in timeable)
                    {
                        for (int w = 0; w < 2; w++) Invoke(l, Prepare(l, testCase)); // warm-up
                        double single = TimeCalls(l, testCase, 1);
                        long byClock = (long)Math.Ceiling(request.SampleTargetMs / Math.Max(single, resolution / 4));
                        long byMemory = Math.Max(1, PreparedCharsBudget / Math.Max(1, testCase.Args.Sum(a => a.GetRawText().Length)));
                        iterations[l] = Math.Clamp(Math.Min(byClock, byMemory), 1, MaxIterations);
                    }
                    for (int sample = 0; sample < request.Samples && timeable.Count > 0; sample++)
                    {
                        if (clock.Elapsed.TotalMilliseconds > request.TimeBudgetMs && sample >= 3) break;
                        // Interleave solutions so slow drift (GC, browser throttling) affects both alike.
                        var order = sample % 2 == 0 ? timeable : [.. Enumerable.Reverse(timeable)];
                        foreach (var l in order) timing[l].Add(TimeCalls(l, testCase, iterations[l]));
                    }
                }
                catch (TargetInvocationException ex)
                {
                    timingError = $"{ex.InnerException?.GetType().Name}: {ex.InnerException?.Message}";
                }

                foreach (var l in loaded)
                {
                    var c = counted[l];
                    var samples = timing.GetValueOrDefault(l) ?? [];
                    string? skipped = c.Limited ? $"Not timed: more than {request.MaxOps:N0} operations at this size."
                        : c.Error is not null ? "Not timed: the solution threw an exception."
                        : timingError is not null ? "Timing stopped: " + timingError
                        : samples.Count == 0 ? "Not timed: time budget used up." : null;
                    results[l].Add(new BenchMeasurement(
                        testCase.Label,
                        samples.Count > 0 && timingError is null ? Median(samples) : null,
                        samples.Count > 0 && timingError is null ? samples.Min() : null,
                        samples.Count,
                        iterations.GetValueOrDefault(l),
                        c.Ops, c.Conditions, c.Reads, c.Limited, c.Result,
                        c.Error?.Type, c.Error?.Message, skipped));
                }
            }
            return new(true, null, [.. loaded.Select(l => new BenchSolutionResult(l.Spec.Label, results[l]))], resolution, Runtime());
        }
        catch (Exception ex) when (ex is FormatException or BadImageFormatException or FileLoadException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return new(false, ex.Message, [], resolution, Runtime());
        }
        finally
        {
            Console.SetOut(originalOut);
            foreach (var l in loaded) { l.PlainContext.Unload(); l.CountingContext.Unload(); }
        }
    }

    private static (Type, MethodInfo?, ConstructorInfo?, MethodInfo?) ResolveEntry(Assembly assembly, BenchSolution s, int argCount)
    {
        var type = assembly.GetType(s.TypeName) ?? throw new InvalidOperationException($"Type {s.TypeName} not found.");
        if (s.DesignMethod is null)
        {
            var method = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == s.MethodName) ?? throw new InvalidOperationException($"Method {s.MethodName} not found.");
            return (type, method, null, null);
        }
        var design = type.GetMethod(s.DesignMethod, BindingFlags.Public | BindingFlags.Instance) ?? throw new InvalidOperationException($"Method {s.DesignMethod} not found.");
        var ctor = type.GetConstructors().FirstOrDefault(c => c.GetParameters().Length == argCount - 1) ?? throw new InvalidOperationException("Constructor not found.");
        return (type, null, ctor, design);
    }

    // ------------------------------------------------------------------ one call, with inputs built beforehand

    private abstract record Prepared;
    private sealed record Call(object? Instance, object?[] Args) : Prepared;
    private sealed record Design(object?[] CtorArgs, List<object?> Calls) : Prepared;

    private static Prepared Prepare(Loaded l, TestCaseRequest c, bool counting = false)
    {
        var (type, method, ctor, design) = counting ? l.Counting : l.Plain;
        if (method is not null)
        {
            var args = method.GetParameters().Select((p, i) => i < c.Args.Count ? RunnerEngine.Convert(c.Args[i], p.ParameterType) : null).ToArray();
            return new Call(method.IsStatic ? null : Activator.CreateInstance(type, nonPublic: true), args);
        }
        var ctorArgs = ctor!.GetParameters().Select((p, i) => RunnerEngine.Convert(c.Args[i], p.ParameterType)).ToArray();
        var paramType = design!.GetParameters()[0].ParameterType;
        return new Design(ctorArgs, [.. c.Args[^1].EnumerateArray().Select(e => RunnerEngine.Convert(e, paramType))]);
    }

    private static object? Invoke(Loaded l, Prepared p, bool counting = false)
    {
        var (_, method, ctor, design) = counting ? l.Counting : l.Plain;
        switch (p)
        {
            case Call call:
                return method!.Invoke(call.Instance, call.Args);
            case Design d:
                object instance = ctor!.Invoke(d.CtorArgs);
                var results = new List<object?>(d.Calls.Count);
                foreach (var x in d.Calls) results.Add(design!.Invoke(instance, [x]));
                return results;
            default:
                return null;
        }
    }

    private static double TimeCalls(Loaded l, TestCaseRequest c, long count)
    {
        var prepared = new Prepared[count];
        for (long i = 0; i < count; i++) prepared[i] = Prepare(l, c); // fresh inputs: some solutions modify them
        long start = Stopwatch.GetTimestamp();
        for (long i = 0; i < count; i++) Invoke(l, prepared[i]);
        long end = Stopwatch.GetTimestamp();
        return (end - start) * 1000.0 / Stopwatch.Frequency / count;
    }

    // ------------------------------------------------------------------ operation count (instrumented build, no trace)

    private sealed record Counted(long? Ops, long? Conditions, long? Reads, bool Limited, string? Result, (string Type, string Message)? Error);

    private static Counted Count(Loaded l, TestCaseRequest c, long maxOps)
    {
        try
        {
            var prepared = Prepare(l, c, counting: true);
            Tr.ResetCounting(maxOps);
            object? value = Invoke(l, prepared, counting: true);
            var (ops, conds, reads) = Tr.Counts;
            string json = prepared is Design
                ? JsonSerializer.Serialize(((List<object?>)value!).Select(v => JsonDocument.Parse(RunnerEngine.ToJson(v, l.Counting.DesignMethod!.ReturnType)).RootElement), TraceJson.Options)
                : RunnerEngine.ToJson(value, l.Counting.Method!.ReturnType);
            return new(ops, conds, reads, false, json, null);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is TraceLimitException)
        {
            var (ops, conds, reads) = Tr.Counts;
            return new(ops, conds, reads, true, null, null);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is { } inner)
        {
            var (ops, conds, reads) = Tr.Counts;
            return new(ops, conds, reads, false, null, (inner.GetType().Name, inner.Message));
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            return new(null, null, null, false, null, ("InputError", ex.Message));
        }
        finally
        {
            Tr.Reset(1);
        }
    }

    // ------------------------------------------------------------------ helpers

    private static double Median(List<double> xs)
    {
        var s = xs.Order().ToList();
        return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
    }

    /// <summary>Smallest observable step of the clock (browsers coarsen performance.now()).</summary>
    private static double TimerResolutionMs()
    {
        double best = double.MaxValue;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            long a = Stopwatch.GetTimestamp(), b = a;
            for (int i = 0; i < 2_000_000 && b == a; i++) b = Stopwatch.GetTimestamp();
            if (b != a) best = Math.Min(best, (b - a) * 1000.0 / Stopwatch.Frequency);
        }
        return best == double.MaxValue ? 1 : best;
    }

    private static string Runtime() =>
        RuntimeInformation.FrameworkDescription + (OperatingSystem.IsBrowser() ? " · WebAssembly (browser)" : " · " + RuntimeInformation.OSDescription);
}
