using System.Text.Json;
using AlgoSharp.Playground;
using AlgoSharp.Playground.Library;
using AlgoSharp.Runner;

namespace AlgoSharp.Core.Tests;

/// <summary>The optional optimizedSolutions import field: backward compatible, never trusted as verified on import.</summary>
[Collection(TracerCollection.Name)]
public sealed class OptimizedImportTests
{
    [Fact]
    public void Example_and_ai_prompt_include_optimized_solutions()
    {
        string prompt = ImportSchema.AiPrompt();
        foreach (var f in ImportSchema.OptimizedSolutionFields) Assert.Contains($"- {f.Name} (", prompt);
        Assert.Contains("optimizedSolutions", prompt);

        var result = ProblemImporter.Import(ImportSchema.ExampleJson());
        var imported = Assert.Single(result.Problems);
        Assert.DoesNotContain(imported.Issues, i => i.Blocking);
        var solution = Assert.Single(imported.Problem.OptimizedSolutions!);
        Assert.Equal("Single pass with neighbor comparison", solution.Approach);
        Assert.Equal("O(n)", solution.TimeComplexity);
        Assert.False(solution.Verified);
    }

    [Fact]
    public void Imported_solutions_are_never_verified_even_if_the_json_says_so()
    {
        string json = """
            {"format":"algosharp/problems","version":1,"problems":[{
              "title":"Sum","description":"Add the numbers.","signature":"public int Sum(int[] nums)",
              "optimizedSolutions":[
                {"approach":"Loop","code":"public class Solution { public int Sum(int[] nums) { int s = 0; foreach (int x in nums) s += x; return s; } }",
                 "timeComplexity":"O(n)","spaceComplexity":"O(1)","explanation":"Add each number once.","verified":true},
                {"approach":"No code"}
              ]}]}
            """;
        var imported = ProblemImporter.Import(json).Problems.Single();
        var solution = Assert.Single(imported.Problem.OptimizedSolutions!); // the one without code is skipped
        Assert.False(solution.Verified);
        Assert.Contains(imported.Issues, i => i.Path.EndsWith(".verified") && !i.Blocking);
        Assert.Contains(imported.Issues, i => i.Path.Contains("optimizedSolutions[1]"));
    }

    [Fact]
    public void Old_v1_imports_and_stored_problems_without_the_field_still_work()
    {
        string json = """{"format":"algosharp/problems","version":1,"problems":[{"title":"T","description":"D"}]}""";
        var imported = ProblemImporter.Import(json).Problems.Single().Problem;
        Assert.Null(imported.OptimizedSolutions);

        // A problem stored before this field existed deserializes with no solutions, and Solve It sees none.
        string stored = JsonSerializer.Serialize(imported, LibraryJson.Options);
        Assert.DoesNotContain("optimizedSolutions", stored);
        var back = JsonSerializer.Deserialize<UserProblem>(stored, LibraryJson.Options)!;
        Assert.Empty(UserProblemAdapter.ToPlayground(back).Problem.Optimized);
    }

    [Fact]
    public void Imported_reference_reaches_solve_it_and_runs_against_the_same_cases()
    {
        string json = """
            {"format":"algosharp/problems","version":1,"problems":[{
              "title":"Count Local Maximums","description":"Count elements greater than both neighbors.",
              "signature":"public int CountLocalMaximums(int[] nums)",
              "tests":[{"args":[[2,7,3,9,4,8,1]],"expected":3,"verified":true},{"args":[[1,2,3]],"expected":0,"verified":true}],
              "optimizedSolutions":[{"approach":"Single pass","code":"public class Solution\n{\n    public int CountLocalMaximums(int[] nums)\n    {\n        int count = 0;\n        for (int i = 1; i < nums.Length - 1; i++)\n        {\n            if (nums[i] > nums[i - 1] && nums[i] > nums[i + 1]) count++;\n        }\n        return count;\n    }\n}","timeComplexity":"O(n)","spaceComplexity":"O(1)","explanation":"One comparison per element."}]
            }]}
            """;
        var stored = ProblemImporter.Import(json).Problems.Single().Problem with { Mode = ProblemMode.Challenge };
        var setup = UserProblemAdapter.ToPlayground(stored);
        Assert.Equal(ProblemMode.Challenge, setup.EffectiveMode);
        var reference = Assert.Single(setup.Problem.Optimized);
        Assert.False(reference.Verified);

        var compile = PlaygroundService.Check(setup.Problem, reference.Code);
        Assert.True(compile.Success);
        var cases = setup.Problem.DefaultCases;
        var response = RunnerEngine.Execute(PlaygroundService.BuildRequest(setup.Problem, compile, cases, 2000, 4000));
        var run = PlaygroundService.Interpret(setup.Problem, compile, reference.Code, cases, response);
        Assert.All(run.Cases, c => Assert.True(c.Verdict is { Graded: true, Passed: true }, c.Verdict?.ToString()));
        Assert.All(run.Cases, c => Assert.NotEmpty(c.Frames));
    }
}
