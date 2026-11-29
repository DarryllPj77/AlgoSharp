namespace AlgoSharp.Playground;

/// <summary>
/// Optimized reference solutions for the built-in problems. Every entry is run by the test suite
/// (OptimizedSolutionTests) against the problem's default cases and its trusted server-side reference answers;
/// that test is what <see cref="OptimizedSolution.Verified"/> stands for.
/// </summary>
public static class OptimizedCatalog
{
    private const string Note = "Checked by AlgoSharp's test suite against this problem's reference answers.";

    public static IReadOnlyList<OptimizedSolution> For(string slug) =>
        BySlug.TryGetValue(slug, out var s) ? [s] : [];

    private static OptimizedSolution S(string approach, string time, string space, string explanation, string? tradeOffs, string code) => new()
    {
        Approach = approach, TimeComplexity = time, SpaceComplexity = space, Explanation = explanation,
        TradeOffs = tradeOffs, Code = code.Trim(), Verified = true, VerificationNote = Note,
    };

    public static readonly IReadOnlyDictionary<string, OptimizedSolution> BySlug = new Dictionary<string, OptimizedSolution>(StringComparer.OrdinalIgnoreCase)
    {
        ["contains-duplicate"] = S("Hash set", "O(n) average; O(n²) worst case with pathological hash collisions", "O(n)",
            "Walk the array once, remembering every value in a HashSet. HashSet.Add returns false when the value is already there, which means a duplicate.",
            "Sorting first and comparing neighbours uses O(1) extra space but takes O(n log n) time and reorders the input.",
            """
            public class Solution
            {
                public bool ContainsDuplicate(int[] nums)
                {
                    var seen = new HashSet<int>();
                    foreach (int x in nums)
                    {
                        if (!seen.Add(x)) return true;
                    }
                    return false;
                }
            }
            """),
        ["valid-anagram"] = S("Letter counting", "O(n)", "O(1) (26 counters)",
            "Two strings are anagrams when every letter appears the same number of times. Count letters up for s and down for t; all counters must end at zero.",
            "Sorting both strings and comparing is simpler to write but O(n log n). The fixed 26-slot array assumes lowercase a-z; use a Dictionary for general text.",
            """
            public class Solution
            {
                public bool IsAnagram(string s, string t)
                {
                    if (s.Length != t.Length) return false;
                    int[] count = new int[26];
                    for (int i = 0; i < s.Length; i++)
                    {
                        count[s[i] - 'a']++;
                        count[t[i] - 'a']--;
                    }
                    foreach (int c in count)
                    {
                        if (c != 0) return false;
                    }
                    return true;
                }
            }
            """),
        ["two-sum"] = S("One-pass hash map", "O(n) average; O(n²) worst case with pathological hash collisions", "O(n)",
            "For each number, the partner it needs is target - number. A Dictionary from value to index answers \"have I seen the partner?\" in O(1) on average, so one pass is enough.",
            "The nested-loop check of every pair needs no extra memory but is O(n²).",
            """
            public class Solution
            {
                public int[] TwoSum(int[] nums, int target)
                {
                    var seenAt = new Dictionary<int, int>();
                    for (int i = 0; i < nums.Length; i++)
                    {
                        int need = target - nums[i];
                        if (seenAt.ContainsKey(need)) return new int[] { seenAt[need], i };
                        seenAt[nums[i]] = i;
                    }
                    return new int[0];
                }
            }
            """),
        ["valid-palindrome"] = S("Two pointers", "O(n)", "O(1)",
            "Move one pointer from each end, skipping characters that aren't letters or digits, and compare the rest case-insensitively.",
            "Building a cleaned, reversed copy is easier to read but uses O(n) extra memory.",
            """
            public class Solution
            {
                public bool IsPalindrome(string s)
                {
                    int left = 0, right = s.Length - 1;
                    while (left < right)
                    {
                        if (!char.IsLetterOrDigit(s[left])) { left++; continue; }
                        if (!char.IsLetterOrDigit(s[right])) { right--; continue; }
                        if (char.ToLower(s[left]) != char.ToLower(s[right])) return false;
                        left++;
                        right--;
                    }
                    return true;
                }
            }
            """),
        ["best-time-to-buy-and-sell-stock"] = S("Running minimum", "O(n)", "O(1)",
            "The best sale on day i buys at the lowest price seen before it. Track that minimum while scanning and keep the largest price - minimum.",
            "Comparing every buy day with every later sell day is O(n²).",
            """
            public class Solution
            {
                public int MaxProfit(int[] prices)
                {
                    int lowest = int.MaxValue, best = 0;
                    foreach (int price in prices)
                    {
                        if (price < lowest) lowest = price;
                        else if (price - lowest > best) best = price - lowest;
                    }
                    return best;
                }
            }
            """),
        ["valid-parentheses"] = S("Stack", "O(n)", "O(n)",
            "Push every opening bracket; a closing bracket must match the most recently opened one, which is on top of the stack. The string is valid if the stack ends empty.",
            "Repeatedly deleting \"()\", \"[]\" and \"{}\" pairs also works but is O(n²).",
            """
            public class Solution
            {
                public bool IsValid(string s)
                {
                    var stack = new Stack<char>();
                    foreach (char c in s)
                    {
                        if (c == '(' || c == '[' || c == '{')
                        {
                            stack.Push(c);
                            continue;
                        }
                        if (stack.Count == 0) return false;
                        char open = stack.Pop();
                        if (c == ')' && open != '(' || c == ']' && open != '[' || c == '}' && open != '{') return false;
                    }
                    return stack.Count == 0;
                }
            }
            """),
        ["binary-search"] = S("Binary search", "O(log n)", "O(1)",
            "The array is sorted, so comparing with the middle element tells which half can contain the target. Each step halves the range.",
            "A linear scan is O(n) but also works on unsorted data. mid = lo + (hi - lo) / 2 avoids integer overflow on huge arrays.",
            """
            public class Solution
            {
                public int Search(int[] nums, int target)
                {
                    int lo = 0, hi = nums.Length - 1;
                    while (lo <= hi)
                    {
                        int mid = lo + (hi - lo) / 2;
                        if (nums[mid] == target) return mid;
                        if (nums[mid] < target) lo = mid + 1;
                        else hi = mid - 1;
                    }
                    return -1;
                }
            }
            """),
        ["reverse-linked-list"] = S("Iterative pointer reversal", "O(n)", "O(1)",
            "Walk the list once and point each node's next back to the previous node. Save the original next first so the rest of the list isn't lost.",
            "The recursive version is shorter but uses O(n) call-stack space.",
            """
            public class Solution
            {
                public ListNode ReverseList(ListNode head)
                {
                    ListNode prev = null, curr = head;
                    while (curr != null)
                    {
                        ListNode next = curr.next;
                        curr.next = prev;
                        prev = curr;
                        curr = next;
                    }
                    return prev;
                }
            }
            """),
        ["merge-two-sorted-lists"] = S("Dummy head and tail pointer", "O(n + m)", "O(1)",
            "Repeatedly attach the smaller front node to the tail of the result. A dummy head avoids special-casing the first node; whatever remains is already sorted and is attached at the end.",
            "The recursive version is elegant but uses O(n + m) stack space.",
            """
            public class Solution
            {
                public ListNode MergeTwoLists(ListNode list1, ListNode list2)
                {
                    var dummy = new ListNode();
                    var tail = dummy;
                    while (list1 != null && list2 != null)
                    {
                        if (list1.val <= list2.val) { tail.next = list1; list1 = list1.next; }
                        else { tail.next = list2; list2 = list2.next; }
                        tail = tail.next;
                    }
                    tail.next = list1 ?? list2;
                    return dummy.next;
                }
            }
            """),
        ["linked-list-cycle"] = S("Floyd's tortoise and hare", "O(n)", "O(1)",
            "A slow pointer moves one step and a fast pointer two. If there is a cycle, the fast pointer eventually laps the slow one; otherwise it reaches the end.",
            "Remembering visited nodes in a HashSet is easier to follow but needs O(n) memory.",
            """
            public class Solution
            {
                public bool HasCycle(ListNode head)
                {
                    ListNode slow = head, fast = head;
                    while (fast != null && fast.next != null)
                    {
                        slow = slow.next;
                        fast = fast.next.next;
                        if (slow == fast) return true;
                    }
                    return false;
                }
            }
            """),
        ["invert-binary-tree"] = S("Recursive swap", "O(n)", "O(h) call stack (h = tree height; O(n) for a degenerate tree)",
            "Invert both subtrees, then swap them. Every node is visited once.",
            "An iterative breadth-first version with a queue avoids deep recursion on very tall trees.",
            """
            public class Solution
            {
                public TreeNode InvertTree(TreeNode root)
                {
                    if (root == null) return null;
                    TreeNode left = InvertTree(root.left);
                    root.left = InvertTree(root.right);
                    root.right = left;
                    return root;
                }
            }
            """),
        ["maximum-depth-of-binary-tree"] = S("Depth-first recursion", "O(n)", "O(h) call stack",
            "The depth of a tree is 1 plus the deeper of its two subtrees; an empty tree has depth 0.",
            "Level-order traversal with a queue gives the same answer iteratively, using O(width) memory instead.",
            """
            public class Solution
            {
                public int MaxDepth(TreeNode root)
                {
                    if (root == null) return 0;
                    return 1 + Math.Max(MaxDepth(root.left), MaxDepth(root.right));
                }
            }
            """),
        ["diameter-of-binary-tree"] = S("Height with a running best", "O(n)", "O(h) call stack",
            "The longest path through a node is height(left) + height(right). Compute heights bottom-up once and keep the largest such sum.",
            "Computing the height separately for every node is simpler to write but O(n²) on unbalanced trees.",
            """
            public class Solution
            {
                private int best;

                public int DiameterOfBinaryTree(TreeNode root)
                {
                    best = 0;
                    Height(root);
                    return best;
                }

                private int Height(TreeNode node)
                {
                    if (node == null) return 0;
                    int left = Height(node.left), right = Height(node.right);
                    best = Math.Max(best, left + right);
                    return 1 + Math.Max(left, right);
                }
            }
            """),
        ["balanced-binary-tree"] = S("Bottom-up height with early exit", "O(n)", "O(h) call stack",
            "Return each subtree's height, or -1 as soon as any subtree is unbalanced, so no height is computed twice.",
            "Checking height(left) and height(right) at every node from the top is easier to read but O(n²) in the worst case.",
            """
            public class Solution
            {
                public bool IsBalanced(TreeNode root)
                {
                    return Check(root) >= 0;
                }

                private int Check(TreeNode node)
                {
                    if (node == null) return 0;
                    int left = Check(node.left), right = Check(node.right);
                    if (left < 0 || right < 0 || Math.Abs(left - right) > 1) return -1;
                    return 1 + Math.Max(left, right);
                }
            }
            """),
        ["same-tree"] = S("Simultaneous recursion", "O(n)", "O(h) call stack",
            "Two trees are the same when their roots match and their left and right subtrees are the same. Stop at the first difference.",
            "Serializing both trees and comparing strings works too but builds O(n) extra data.",
            """
            public class Solution
            {
                public bool IsSameTree(TreeNode p, TreeNode q)
                {
                    if (p == null || q == null) return p == q;
                    return p.val == q.val && IsSameTree(p.left, q.left) && IsSameTree(p.right, q.right);
                }
            }
            """),
        ["subtree-of-another-tree"] = S("Compare at every node", "O(m · n) worst case (m, n = tree sizes); usually much faster", "O(h) call stack",
            "At each node of root, check whether the tree starting there is identical to subRoot.",
            "A linear O(m + n) approach exists (serialize both trees, then string matching such as KMP), but it is considerably more complex. For trees of this size the simple version is the better learning reference.",
            """
            public class Solution
            {
                public bool IsSubtree(TreeNode root, TreeNode subRoot)
                {
                    if (root == null) return false;
                    return Same(root, subRoot) || IsSubtree(root.left, subRoot) || IsSubtree(root.right, subRoot);
                }

                private bool Same(TreeNode a, TreeNode b)
                {
                    if (a == null || b == null) return a == b;
                    return a.val == b.val && Same(a.left, b.left) && Same(a.right, b.right);
                }
            }
            """),
        ["kth-largest-element-in-a-stream"] = S("Min-heap of size k", "O(log k) per Add; O(n log k) to build", "O(k)",
            "Keep only the k largest values in a min-heap. Its smallest element, at the top, is the k-th largest overall.",
            "Sorting all values on every Add is O(n log n) per call.",
            """
            public class KthLargest
            {
                private readonly PriorityQueue<int, int> heap = new();
                private readonly int k;

                public KthLargest(int k, int[] nums)
                {
                    this.k = k;
                    foreach (int x in nums) Add(x);
                }

                public int Add(int val)
                {
                    heap.Enqueue(val, val);
                    if (heap.Count > k) heap.Dequeue();
                    return heap.Peek();
                }
            }
            """),
        ["last-stone-weight"] = S("Max-heap", "O(n log n)", "O(n)",
            "Always smash the two heaviest stones: a max-heap (priority = -weight) returns them in O(log n) each time.",
            "Re-sorting the list after every smash is O(n² log n).",
            """
            public class Solution
            {
                public int LastStoneWeight(int[] stones)
                {
                    var heap = new PriorityQueue<int, int>();
                    foreach (int s in stones) heap.Enqueue(s, -s);
                    while (heap.Count > 1)
                    {
                        int y = heap.Dequeue(), x = heap.Dequeue();
                        if (y != x) heap.Enqueue(y - x, -(y - x));
                    }
                    return heap.Count == 0 ? 0 : heap.Peek();
                }
            }
            """),
        ["climbing-stairs"] = S("Dynamic programming with two variables", "O(n)", "O(1)",
            "Ways to reach step i = ways(i - 1) + ways(i - 2), a Fibonacci recurrence. Only the last two values are needed, so two variables replace the whole table.",
            "A dp array is easier to inspect step by step but uses O(n) memory; plain recursion without memoization is exponential.",
            """
            public class Solution
            {
                public int ClimbStairs(int n)
                {
                    int twoBack = 1, oneBack = 1;
                    for (int i = 2; i <= n; i++)
                    {
                        int current = oneBack + twoBack;
                        twoBack = oneBack;
                        oneBack = current;
                    }
                    return oneBack;
                }
            }
            """),
        ["min-cost-climbing-stairs"] = S("Dynamic programming with two variables", "O(n)", "O(1)",
            "The cheapest way to stand on step i comes from step i - 1 or i - 2 plus that step's cost. Keep only the last two totals.",
            "A full dp array makes the table visible but uses O(n) memory.",
            """
            public class Solution
            {
                public int MinCostClimbingStairs(int[] cost)
                {
                    int twoBack = 0, oneBack = 0;
                    for (int i = 2; i <= cost.Length; i++)
                    {
                        int current = Math.Min(oneBack + cost[i - 1], twoBack + cost[i - 2]);
                        twoBack = oneBack;
                        oneBack = current;
                    }
                    return oneBack;
                }
            }
            """),
        ["meeting-rooms"] = S("Sort by start time", "O(n log n)", "O(log n) for sorting (in place)",
            "After sorting by start time, a person can attend everything only if each meeting starts no earlier than the previous one ends.",
            "Comparing every pair of meetings needs no sorting but is O(n²). Sorting in place reorders the caller's array.",
            """
            public class Solution
            {
                public bool CanAttendMeetings(int[][] intervals)
                {
                    Array.Sort(intervals, (a, b) => a[0].CompareTo(b[0]));
                    for (int i = 1; i < intervals.Length; i++)
                    {
                        if (intervals[i][0] < intervals[i - 1][1]) return false;
                    }
                    return true;
                }
            }
            """),
        ["happy-number"] = S("Floyd's cycle detection", "O(log n)", "O(1)",
            "Repeated digit-square sums either reach 1 or loop forever. Run a slow and a fast sequence: they meet inside the loop, and the number is happy if that meeting point is 1.",
            "Remembering seen numbers in a HashSet is more intuitive but uses extra memory.",
            """
            public class Solution
            {
                public bool IsHappy(int n)
                {
                    int slow = n, fast = Next(n);
                    while (fast != 1 && slow != fast)
                    {
                        slow = Next(slow);
                        fast = Next(Next(fast));
                    }
                    return fast == 1;
                }

                private int Next(int n)
                {
                    int sum = 0;
                    while (n > 0)
                    {
                        int digit = n % 10;
                        sum += digit * digit;
                        n /= 10;
                    }
                    return sum;
                }
            }
            """),
        ["plus-one"] = S("Carry from the right", "O(n) worst case (all nines); O(1) typically", "O(1), or O(n) when a new leading digit is needed",
            "Add one to the last digit; a 9 becomes 0 and carries left. Stop at the first digit below 9. Only all-nines needs a longer array.",
            "Converting to a number overflows for long inputs, so working digit by digit is the safe approach.",
            """
            public class Solution
            {
                public int[] PlusOne(int[] digits)
                {
                    for (int i = digits.Length - 1; i >= 0; i--)
                    {
                        if (digits[i] < 9)
                        {
                            digits[i]++;
                            return digits;
                        }
                        digits[i] = 0;
                    }
                    int[] result = new int[digits.Length + 1];
                    result[0] = 1;
                    return result;
                }
            }
            """),
        ["single-number"] = S("XOR", "O(n)", "O(1)",
            "x ^ x = 0 and x ^ 0 = x, so XOR-ing all numbers cancels every pair and leaves the single one.",
            "Counting with a Dictionary or HashSet is easier to explain but uses O(n) memory.",
            """
            public class Solution
            {
                public int SingleNumber(int[] nums)
                {
                    int result = 0;
                    foreach (int n in nums) result ^= n;
                    return result;
                }
            }
            """),
        ["number-of-1-bits"] = S("Brian Kernighan's trick", "O(k), k = number of set bits (at most 32)", "O(1)",
            "n & (n - 1) clears the lowest set bit, so the loop runs once per 1-bit instead of once per bit position.",
            "Checking all 32 bits one by one is equally simple and always takes 32 steps.",
            """
            public class Solution
            {
                public int HammingWeight(int n)
                {
                    int count = 0;
                    while (n != 0)
                    {
                        n &= n - 1;
                        count++;
                    }
                    return count;
                }
            }
            """),
        ["counting-bits"] = S("Dynamic programming on bits", "O(n)", "O(1) extra (the output array is required)",
            "i >> 1 drops the last bit of i, so bits(i) = bits(i >> 1) + (i & 1): each answer reuses an earlier one.",
            "Counting bits separately for every number is O(n log n).",
            """
            public class Solution
            {
                public int[] CountBits(int n)
                {
                    int[] ans = new int[n + 1];
                    for (int i = 1; i <= n; i++)
                    {
                        ans[i] = ans[i >> 1] + (i & 1);
                    }
                    return ans;
                }
            }
            """),
        ["reverse-bits"] = S("Shift and collect", "O(1) (always 32 steps)", "O(1)",
            "Take the lowest bit of n and push it onto the right of the result, 32 times.",
            "Divide-and-conquer bit masks reverse in 5 steps instead of 32; faster, but much harder to read.",
            """
            public class Solution
            {
                public uint reverseBits(uint n)
                {
                    uint result = 0;
                    for (int i = 0; i < 32; i++)
                    {
                        result = (result << 1) | (n & 1);
                        n >>= 1;
                    }
                    return result;
                }
            }
            """),
        ["missing-number"] = S("Gauss sum", "O(n)", "O(1)",
            "0 + 1 + … + n = n(n + 1) / 2. Subtracting every number present leaves the missing one.",
            "For very large n the sum can overflow int; XOR-ing indices and values avoids that. Sorting or a HashSet also work but cost more time or memory.",
            """
            public class Solution
            {
                public int MissingNumber(int[] nums)
                {
                    int n = nums.Length;
                    int missing = n * (n + 1) / 2;
                    foreach (int x in nums) missing -= x;
                    return missing;
                }
            }
            """),
    };
}
