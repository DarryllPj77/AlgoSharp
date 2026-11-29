using System.Text.Json;

namespace AlgoSharp.Playground;

public sealed record ScalingScenario(string Key, string Label, string Note);

/// <summary>
/// How to grow one problem's input for Complexity Scaling. <see cref="Generate"/> returns parsed arguments (the same
/// shape <see cref="PlaygroundProblem.Parse"/> produces) that satisfy the problem's own input rules, so both solutions
/// get identical, valid inputs and the server's reference answers can check the results.
/// </summary>
public sealed record ScalingSpec(string SizeMeaning, IReadOnlyList<int> Sizes, IReadOnlyList<ScalingScenario> Scenarios, Func<int, string, Random, JsonElement[]> Generate)
{
    public JsonElement[] For(int size, string scenario) => Generate(size, scenario, new Random(size * 7919 + scenario.Length));
}

/// <summary>
/// Input generators for the built-in problems where growing the input is meaningful. Sizes go beyond the visualizer's
/// 20-element limit because scaling runs are benchmarks (no traces); problems with small natural limits (Climbing
/// Stairs: n ≤ 30 to stay inside int) only offer sizes within them.
/// </summary>
public static class ScalingCatalog
{
    private static readonly int[] Standard = [10, 100, 1_000, 10_000];

    public static ScalingSpec? For(string slug) => Specs.GetValueOrDefault(slug);

    private static JsonElement J(object value) => JsonSerializer.SerializeToElement(value);

    private static int[] DistinctShuffled(Random r, int n, int spread = 3)
    {
        var values = Enumerable.Range(0, n).Select(i => i * spread - n).ToArray();
        r.Shuffle(values);
        return values;
    }

    private static string Letters(Random r, int n) => new([.. Enumerable.Range(0, n).Select(_ => (char)('a' + r.Next(26)))]);

    private static ScalingScenario W(string label, string note) => new("worst", label, note);
    private static ScalingScenario A(string label, string note) => new("average", label, note);
    private static ScalingScenario B(string label, string note) => new("best", label, note);

    private static readonly Dictionary<string, ScalingSpec> Specs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["two-sum"] = new("n = nums.Length", Standard,
            [W("Pair at the very end", "Nested loops must check almost every pair before finding it."), A("Pair at random positions", "On average the pair is found part-way through.")],
            (n, s, r) =>
            {
                // Exactly one valid pair: all values are distinct and even except one odd value at i, and the target is
                // odd, so any pair summing to it must use nums[i] and the unique partner nums[j]. Brute force can't stop early.
                var nums = DistinctShuffled(r, n, spread: 2).Select(x => x * 2).ToArray();
                int i = s == "worst" ? n - 2 : r.Next(n - 1), j = s == "worst" ? n - 1 : r.Next(i + 1, n);
                nums[i] = 4 * n + 1; // odd and larger than every even value, so it stays distinct
                return [J(nums), J(nums[i] + nums[j])];
            }),
        ["contains-duplicate"] = new("n = nums.Length", Standard,
            [W("No duplicates", "Every value has to be checked."), B("Duplicate at the start", "Both approaches can stop almost immediately.")],
            (n, s, r) =>
            {
                var nums = DistinctShuffled(r, n);
                if (s == "best") nums[1] = nums[0];
                return [J(nums)];
            }),
        ["valid-anagram"] = new("n = s.Length", Standard,
            [W("Anagram (full scan)", "Every letter must be compared."), A("Last letter differs", "Not an anagram, found only at the end.")],
            (n, s, r) =>
            {
                string a = Letters(r, n);
                var chars = a.ToCharArray();
                r.Shuffle(chars);
                if (s == "average") chars[^1] = chars[^1] == 'z' ? 'a' : (char)(chars[^1] + 1);
                return [J(a), J(new string(chars))];
            }),
        ["valid-palindrome"] = new("n = s.Length", Standard,
            [W("A palindrome", "Both ends have to meet in the middle."), A("Random text", "Usually fails within the first few comparisons.")],
            (n, s, r) =>
            {
                if (s == "average") return [J(Letters(r, n))];
                string half = Letters(r, n / 2);
                return [J(half + (n % 2 == 1 ? "x" : "") + new string([.. half.Reverse()]))];
            }),
        ["best-time-to-buy-and-sell-stock"] = new("n = prices.Length", Standard,
            [A("Random prices", "Typical ups and downs."), W("Falling prices", "No profit possible; every pair is checked by brute force.")],
            (n, s, r) => [J(s == "worst" ? Enumerable.Range(0, n).Select(i => n - i).ToArray() : Enumerable.Range(0, n).Select(_ => r.Next(0, 10_000)).ToArray())]),
        ["binary-search"] = new("n = nums.Length", Standard,
            [W("Target missing", "A linear scan reads everything; binary search still halves."), A("Target present", "Somewhere random in the array.")],
            (n, s, r) =>
            {
                var nums = Enumerable.Range(0, n).Select(i => i * 2).ToArray();
                return [J(nums), J(s == "worst" ? 2 * n + 1 : nums[r.Next(n)])];
            }),
        ["missing-number"] = new("n = nums.Length", Standard,
            [A("Random missing value", "0..n shuffled, one value removed.")],
            (n, s, r) =>
            {
                int missing = r.Next(n + 1);
                var nums = Enumerable.Range(0, n + 1).Where(x => x != missing).ToArray();
                r.Shuffle(nums);
                return [J(nums)];
            }),
        ["single-number"] = new("n = nums.Length", Standard,
            [A("Pairs shuffled", "Every value twice except one.")],
            (n, s, r) =>
            {
                int pairs = Math.Max(1, (n - 1) / 2);
                var nums = Enumerable.Range(1, pairs).SelectMany(x => new[] { x, x }).Append(pairs + 1).ToArray();
                r.Shuffle(nums);
                return [J(nums)];
            }),
        ["plus-one"] = new("n = digits.Length", Standard,
            [W("All nines", "The carry ripples through every digit."), B("Random digits", "Usually only the last digit changes.")],
            (n, s, r) =>
            {
                var digits = s == "worst" ? Enumerable.Repeat(9, n).ToArray() : Enumerable.Range(0, n).Select(i => i == 0 ? r.Next(1, 10) : r.Next(10)).ToArray();
                return [J(digits)];
            }),
        ["climbing-stairs"] = new("n = number of stairs (at most 30 here, so the answer fits in an int)", [5, 10, 20, 30],
            [A("n stairs", "The answer grows like the Fibonacci numbers.")],
            (n, s, r) => [J(n)]),
        ["reverse-linked-list"] = new("n = list length", Standard,
            [A("n nodes", "Values 1..n.")],
            (n, s, r) => [J(Enumerable.Range(1, n).ToArray())]),
        ["merge-two-sorted-lists"] = new("n = total nodes in both lists", Standard,
            [A("Interleaved values", "Two sorted lists of n/2 nodes each.")],
            (n, s, r) =>
            {
                var all = Enumerable.Range(0, n).Select(_ => r.Next(0, 100_000)).Order().ToList();
                return [J(all.Where((_, i) => i % 2 == 0).ToArray()), J(all.Where((_, i) => i % 2 == 1).ToArray())];
            }),
        ["linked-list-cycle"] = new("n = list length", Standard,
            [W("No cycle", "The fast pointer runs to the end."), A("Cycle back to the head", "The pointers meet inside the loop.")],
            (n, s, r) => [J(Enumerable.Range(1, n).ToArray()), J(s == "worst" ? -1 : 0)]),
        ["valid-parentheses"] = new("n = s.Length", Standard,
            [W("Deeply nested", "((([[[{{{...}}}]]]))): the stack grows to n/2."), A("Many short groups", "()[]{}()[]{}...")],
            (n, s, r) =>
            {
                int half = n / 2;
                string open = "([{", close = ")]}";
                if (s == "average") return [J(string.Concat(Enumerable.Range(0, half).Select(i => $"{open[i % 3]}{close[i % 3]}")))];
                var opens = Enumerable.Range(0, half).Select(i => open[i % 3]).ToArray();
                return [J(new string(opens) + new string([.. opens.Reverse().Select(c => close[open.IndexOf(c)])]))];
            }),
        ["maximum-depth-of-binary-tree"] = new("n = number of nodes", Standard,
            [A("Complete tree", "Filled level by level (depth ≈ log₂ n).")],
            (n, s, r) => [J(Enumerable.Range(1, n).ToArray())]),
    };
}
