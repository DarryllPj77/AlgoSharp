using AlgoSharp.Playground;
using AlgoSharp.Runner;

namespace AlgoSharp.Core.Tests;

/// <summary>
/// What "verified" means for built-in optimized solutions: each one compiles, is traceable, and passes the
/// problem's default cases and random cases against the trusted server-side reference answers.
/// </summary>
[Collection(TracerCollection.Name)]
public sealed class OptimizedSolutionTests
{
    public static TheoryData<string> Slugs => [.. PlaygroundCatalog.All.Select(p => p.Slug)];

    [Fact]
    public void Every_built_in_problem_has_one_complete_reference()
    {
        foreach (var p in PlaygroundCatalog.All)
        {
            var s = Assert.Single(p.Optimized);
            Assert.True(s.Verified);
            Assert.False(string.IsNullOrWhiteSpace(s.Approach), p.Slug);
            Assert.False(string.IsNullOrWhiteSpace(s.TimeComplexity), p.Slug);
            Assert.False(string.IsNullOrWhiteSpace(s.SpaceComplexity), p.Slug);
            Assert.False(string.IsNullOrWhiteSpace(s.Explanation), p.Slug);
        }
        Assert.Equal(PlaygroundCatalog.All.Count, OptimizedCatalog.BySlug.Count);
    }

    [Theory]
    [MemberData(nameof(Slugs))]
    public void Reference_passes_default_and_random_cases(string slug)
    {
        var problem = PlaygroundCatalog.Find(slug)!;
        string code = problem.Optimized[0].Code;
        var compile = PlaygroundService.Check(problem, code);
        Assert.True(compile.Success, slug + ": " + string.Join("\n", compile.Errors.Select(e => $"{e.Line}: {e.Message}")));

        var cases = problem.DefaultCases.ToList();
        if (problem.RandomCase is { } random)
        {
            var rng = new Random(42);
            for (int i = 0; i < 6; i++) cases.Add(new PlaygroundCase($"Random {i + 1}", random(rng)));
        }
        foreach (var chunk in cases.Chunk(10))
        {
            var response = RunnerEngine.Execute(PlaygroundService.BuildRequest(problem, compile, chunk, 5000, 4000));
            Assert.True(response.Ok, response.Error);
            var run = PlaygroundService.Interpret(problem, compile, code, chunk, response);
            Assert.All(run.Cases, c => Assert.True(c.Verdict?.Passed == true, $"{slug} {c.Case.Label}: {c.Verdict}"));
            Assert.All(run.Cases, c => Assert.NotEmpty(c.Frames));
        }
    }
}
