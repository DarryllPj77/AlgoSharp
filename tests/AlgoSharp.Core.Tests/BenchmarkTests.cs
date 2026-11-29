using System.Text.Json;
using AlgoSharp.Playground;
using AlgoSharp.Playground.Compilation;
using AlgoSharp.Playground.Execution;
using AlgoSharp.Runner;
using AlgoSharp.Tracing;

namespace AlgoSharp.Core.Tests;

/// <summary>The algorithm race / complexity scaling path, run in-process exactly as the browser worker runs it.</summary>
[Collection(TracerCollection.Name)]
public sealed class BenchmarkTests
{
    private const string BruteTwoSum = """
        public class Solution
        {
            public int[] TwoSum(int[] nums, int target)
            {
                for (int i = 0; i < nums.Length; i++)
                    for (int j = i + 1; j < nums.Length; j++)
                        if (nums[i] + nums[j] == target) return new int[] { i, j };
                return new int[0];
            }
        }
        """;

    private static (PlaygroundProblem P, CompileResult Yours, CompileResult Ref) Compile(string slug, string yours)
    {
        var p = PlaygroundCatalog.Find(slug)!;
        var a = CodeCompiler.Compile(yours, p.Entry, alsoPlain: true);
        var b = CodeCompiler.Compile(p.Optimized[0].Code, p.Entry, alsoPlain: true);
        Assert.True(a.Success && b.Success);
        Assert.NotNull(a.PlainAssembly);
        Assert.NotEqual(a.PlainAssembly!.Length, a.Assembly!.Length); // the timed build has no tracing hooks
        return (p, a, b);
    }

    private static BenchResponse Run(BenchRequest request)
    {
        // Through JSON, as between the page and the worker.
        var roundTrip = JsonSerializer.Deserialize<BenchRequest>(JsonSerializer.Serialize(request, TraceJson.Options), TraceJson.Options)!;
        string envelope = JsonSerializer.Serialize(new { status = "ok", response = JsonSerializer.Serialize(BenchEngine.Execute(roundTrip), TraceJson.Options) }, TraceJson.Options);
        var (response, error) = BenchExecution.Interpret(envelope, request, 30);
        Assert.Null(error);
        return response!;
    }

    [Fact]
    public void Race_times_and_counts_both_solutions_on_the_same_cases_with_correct_results()
    {
        var (p, yours, reference) = Compile("two-sum", BruteTwoSum);
        var inputs = p.DefaultCases.Select(c => BenchExecution.Input(p, c.Label, p.Parse(c.Args))).ToList();
        var response = Run(BenchExecution.Request(p, yours, reference, inputs, BenchExecution.RaceMaxOps, 3));

        Assert.Equal(["yours", "optimized"], response.Solutions.Select(s => s.Label));
        foreach (var s in response.Solutions)
        {
            Assert.Equal(inputs.Count, s.Cases.Count);
            for (int i = 0; i < inputs.Count; i++)
            {
                var m = s.Cases[i];
                Assert.True(m.MedianMs > 0, $"{s.Label} {m.Case}: {m.Skipped}");
                Assert.True(m.Samples >= 3 && m.Iterations >= 1);
                Assert.True(m.Ops > 0 && !m.OpsLimited);
                Assert.True(p.Check(inputs[i].Parsed, m.ResultJson).Passed, $"{s.Label} {m.Case}");
            }
        }
    }

    [Fact]
    public void Scaling_shows_quadratic_versus_linear_operation_growth()
    {
        var (p, yours, reference) = Compile("two-sum", BruteTwoSum);
        var spec = ScalingCatalog.For("two-sum")!;
        var ops = new Dictionary<int, (long Yours, long Ref)>();
        foreach (int n in new[] { 100, 1000 })
        {
            var input = BenchExecution.Input(p, $"n = {n}", spec.For(n, "worst"));
            var r = Run(BenchExecution.Request(p, yours, reference, [input], BenchExecution.ScalingMaxOps, 3));
            var (a, b) = (r.Solutions[0].Cases[0], r.Solutions[1].Cases[0]);
            Assert.True(p.Check(input.Parsed, a.ResultJson).Passed);
            Assert.True(p.Check(input.Parsed, b.ResultJson).Passed);
            ops[n] = (a.Ops!.Value, b.Ops!.Value);
        }
        // 10x the input: roughly 100x the work for nested loops, roughly 10x for the hash map.
        Assert.InRange((double)ops[1000].Yours / ops[100].Yours, 60, 140);
        Assert.InRange((double)ops[1000].Ref / ops[100].Ref, 7, 13);
    }

    [Fact]
    public void Runaway_growth_is_stopped_by_the_operation_cap_before_any_timing()
    {
        const string recursive = """
            public class Solution
            {
                public int ClimbStairs(int n)
                {
                    if (n <= 1) return 1;
                    return ClimbStairs(n - 1) + ClimbStairs(n - 2);
                }
            }
            """;
        var (p, yours, reference) = Compile("climbing-stairs", recursive);
        var input = BenchExecution.Input(p, "n = 30", ScalingCatalog.For("climbing-stairs")!.For(30, "average"));
        var r = Run(BenchExecution.Request(p, yours, reference, [input], 200_000, 3));
        var (a, b) = (r.Solutions[0].Cases[0], r.Solutions[1].Cases[0]);
        Assert.True(a.OpsLimited);
        Assert.Null(a.MedianMs);
        Assert.Contains("operations", a.Skipped);
        Assert.False(b.OpsLimited);
        Assert.True(p.Check(input.Parsed, b.ResultJson).Passed);
    }

    [Theory]
    [InlineData("two-sum")] [InlineData("contains-duplicate")] [InlineData("valid-anagram")] [InlineData("valid-palindrome")]
    [InlineData("best-time-to-buy-and-sell-stock")] [InlineData("binary-search")] [InlineData("missing-number")] [InlineData("single-number")]
    [InlineData("plus-one")] [InlineData("climbing-stairs")] [InlineData("reverse-linked-list")] [InlineData("merge-two-sorted-lists")]
    [InlineData("linked-list-cycle")] [InlineData("valid-parentheses")] [InlineData("maximum-depth-of-binary-tree")]
    public void Every_scaling_generator_produces_valid_inputs_the_reference_solves(string slug)
    {
        var p = PlaygroundCatalog.Find(slug)!;
        var spec = ScalingCatalog.For(slug)!;
        var compiled = CodeCompiler.Compile(p.Optimized[0].Code, p.Entry, alsoPlain: true);
        foreach (var scenario in spec.Scenarios)
        {
            int n = spec.Sizes[1];
            var parsed = spec.For(n, scenario.Key);
            if (p.Validate?.Invoke(parsed) is { } invalid && !invalid.Contains("between")) Assert.Fail($"{slug}/{scenario.Key}: {invalid}");
            var input = BenchExecution.Input(p, $"n = {n}", parsed);
            var r = Run(BenchExecution.Request(p, compiled, compiled, [input], BenchExecution.ScalingMaxOps, 2));
            Assert.True(p.Check(parsed, r.Solutions[1].Cases[0].ResultJson).Passed, $"{slug}/{scenario.Key}");
        }
    }

    [Theory]
    [InlineData("O(n)", Growth.Linear)] [InlineData("O(n²) worst case", Growth.Quadratic)] [InlineData("O(n log n)", Growth.LinearLog)]
    [InlineData("O(log n)", Growth.Log)] [InlineData("O(1)", Growth.Constant)] [InlineData("O(2^n)", Growth.Exponential)]
    [InlineData("O(n) average; O(n²) worst case with pathological hash collisions", Growth.Linear)] [InlineData("depends on the number of calls", Growth.Unknown)]
    public void Big_o_strings_map_to_growth_shapes(string text, Growth expected) => Assert.Equal(expected, GrowthCurve.Parse(text));

    [Fact]
    public void Forged_benchmark_answers_are_rejected()
    {
        var (p, yours, reference) = Compile("two-sum", BruteTwoSum);
        var request = BenchExecution.Request(p, yours, reference, [BenchExecution.Input(p, "x", p.Parse(p.DefaultCases[0].Args))], 1000, 3);
        string Env(BenchResponse r) => JsonSerializer.Serialize(new { status = "ok", response = JsonSerializer.Serialize(r, TraceJson.Options) }, TraceJson.Options);
        var m = new BenchMeasurement("x", -5, 1, 3, 1, 10, 1, 1, false, "[]", null, null, null);
        Assert.NotNull(BenchExecution.Interpret(Env(new BenchResponse(true, null, [new("yours", [m]), new("optimized", [m])], 0.1, "x")), request, 30).Error);
        var tooMany = new BenchMeasurement("x", 1, 1, 3, 1, 10_000_000, 1, 1, false, "[]", null, null, null);
        Assert.NotNull(BenchExecution.Interpret(Env(new BenchResponse(true, null, [new("yours", [tooMany]), new("optimized", [tooMany])], 0.1, "x")), request, 30).Error);
        Assert.NotNull(BenchExecution.Interpret("""{"status":"timeout"}""", request, 30).Error);
    }
}
