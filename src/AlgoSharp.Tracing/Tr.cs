using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace AlgoSharp.Tracing;

/// <summary>Thrown when the event budget is exhausted (likely an infinite loop).</summary>
public sealed class TraceLimitException(string message) : Exception(message);

/// <summary>
/// Runtime hooks called by instrumented user code. Each statement opens a pending event;
/// reads and lookups that happen while it runs attach to it, and the variable snapshot is
/// taken when the next event starts, so an event shows the state <em>after</em> its line ran.
/// </summary>
public static class Tr
{
    private sealed class Frame(string method)
    {
        public readonly string Method = method;
        public readonly Dictionary<string, object?> Vars = [];
        public readonly List<string> Order = [];
    }

    private sealed class Pending
    {
        public TraceEventKind Kind;
        public int Line;
        public string? Text;
        public bool? Result;
        public Frame Frame = null!;
        public int Depth;
        public readonly List<TraceAccess> Accesses = [];
    }

    private const int MaxItems = 64;

    private static readonly List<TraceEvent> events = [];
    private static readonly Stack<Frame> frames = new();
    private static readonly ConditionalWeakTable<object, object> refs = [];
    private static Pending? pending;
    private static int nextRef = 1;
    private static int maxEvents = 2000;
    private static long hardLimit = 4000;
    private static long calls;

    /// <summary>True once the budget is exhausted; instrumented catch clauses let the abort through.</summary>
    public static bool Aborting { get; private set; }

    // Count-only mode (benchmarks): hooks just count statements, condition checks and element reads.
    // No events, snapshots or formatting, so counting stays cheap on large inputs.
    private static bool counting;
    private static long opLimit, ops, conditions, reads;

    /// <summary>Starts a count-only run; it stops with <see cref="TraceLimitException"/> after <paramref name="maxOps"/> operations.</summary>
    public static void ResetCounting(long maxOps)
    {
        Reset(1);
        counting = true;
        opLimit = maxOps;
        ops = conditions = reads = 0;
    }

    /// <summary>Operations (statements, condition checks, calls and returns), condition checks, and element reads/lookups.</summary>
    public static (long Ops, long Conditions, long Reads) Counts => (ops, conditions, reads);

    private static void Count(bool condition)
    {
        if (condition) conditions++;
        if (++ops > opLimit || Aborting)
        {
            Aborting = true;
            throw new TraceLimitException($"Stopped after {opLimit:N0} operations.");
        }
    }

    public static int CurrentLine { get; private set; }

    public static void Reset(int eventBudget)
    {
        counting = false;
        events.Clear();
        frames.Clear();
        pending = null;
        maxEvents = eventBudget;
        hardLimit = (long)eventBudget * 50;
        calls = 0;
        Aborting = false;
        CurrentLine = 0;
        fault = null;
        faultEvent = null;
        frames.Push(new Frame("<entry>"));
    }

    /// <summary>Closes the last pending event and returns the trace.</summary>
    public static List<TraceEvent> Finish()
    {
        Flush();
        return [.. events];
    }

    /// <summary>Records the exception that ended execution, with the variables at that point.</summary>
    public static void RecordException(Exception ex)
    {
        Flush();
        if (ReferenceEquals(fault, ex) && faultEvent is not null)
        {
            events.Add(faultEvent with { Seq = events.Count });
            return;
        }
        var frame = frames.Count > 0 ? frames.Peek() : new Frame("<entry>");
        events.Add(new TraceEvent(events.Count, TraceEventKind.Exception, CurrentLine, frame.Method, Math.Max(0, frames.Count - 1),
            $"{ex.GetType().Name}: {ex.Message}", null, Snapshot(frame), []));
    }

    private static Exception? fault;
    private static TraceEvent? faultEvent;

    /// <summary>
    /// Called from an exception filter in every instrumented method. Filters run before the stack
    /// unwinds, innermost frame first, so this captures the variables where the exception happened.
    /// Always returns false: the exception keeps propagating unchanged.
    /// </summary>
    public static bool Fault(Exception ex)
    {
        if (counting || ReferenceEquals(fault, ex)) return false;
        Flush();
        fault = ex;
        var frame = frames.Peek();
        faultEvent = new TraceEvent(0, TraceEventKind.Exception, CurrentLine, frame.Method, Math.Max(0, frames.Count - 1),
            $"{ex.GetType().Name}: {ex.Message}", null, Snapshot(frame), []);
        return false;
    }

    // ---------------------------------------------------------------- hooks

    public static void Step(int line)
    {
        if (counting) { Count(false); return; }
        Open(TraceEventKind.Line, line, null, null);
    }

    public static bool Cond(bool value, int line, string text)
    {
        if (counting) { Count(true); return value; }
        Open(TraceEventKind.Condition, line, text, value);
        return value;
    }

    /// <summary>Records variables, returns true (used inside loop conditions).</summary>
    public static bool Vars(params (string Name, object? Value)[] vars)
    {
        if (counting) return true;
        // Loop variables change in the incrementor, which belongs to the next condition, not the last body line.
        Flush();
        foreach (var (name, value) in vars) Set(name, value);
        return true;
    }

    public static TValue Set<TValue>(string name, TValue value)
    {
        if (counting) return value;
        var frame = frames.Peek();
        if (!frame.Vars.ContainsKey(name)) frame.Order.Add(name);
        frame.Vars[name] = value;
        return value;
    }

    public static void Enter(string method, int line, params (string Name, object? Value)[] args)
    {
        if (counting) { Count(false); return; }
        Flush();
        var frame = new Frame(method);
        frames.Push(frame);
        foreach (var (name, value) in args)
        {
            frame.Order.Add(name);
            frame.Vars[name] = value;
        }
        Open(TraceEventKind.Enter, line, method, null);
    }

    public static void Exit()
    {
        if (counting) return;
        Flush();
        if (frames.Count > 1) frames.Pop();
    }

    public static TValue Ret<TValue>(TValue value, int line)
    {
        if (counting) { Count(false); return value; }
        Open(TraceEventKind.Return, line, Format(Describe(value)), null);
        return value;
    }

    public static TElement Read<TElement>(TElement[] array, int index, string arrayName, string? indexName)
    {
        TElement value = array[index];
        if (counting) { reads++; return value; }
        Access(array, "read", index.ToString(CultureInfo.InvariantCulture), indexName, null);
        return value;
    }

    public static TElement Read<TElement>(List<TElement> list, int index, string listName, string? indexName)
    {
        TElement value = list[index];
        if (counting) { reads++; return value; }
        Access(list, "read", index.ToString(CultureInfo.InvariantCulture), indexName, null);
        return value;
    }

    public static char Read(string text, int index, string textName, string? indexName)
    {
        char value = text[index];
        if (counting) { reads++; return value; }
        Access(text, "read", index.ToString(CultureInfo.InvariantCulture), indexName, null);
        return value;
    }

    public static TValue ReadKey<TKey, TValue>(Dictionary<TKey, TValue> map, TKey key, string mapName) where TKey : notnull
    {
        if (counting) { reads++; return map[key]; }
        Access(map, "read", Text(key), null, map.ContainsKey(key));
        return map[key];
    }

    /// <summary>Records a key lookup on a dictionary or set, then passes the key through.</summary>
    public static TKey Key<TKey>(object container, TKey key)
    {
        if (counting) { reads++; return key; }
        bool? hit = container switch
        {
            IDictionary d when key is not null => d.Contains(key),
            _ => ContainsViaInterface(container, key),
        };
        Access(container, "probe", Text(key), null, hit);
        return key;
    }

    // ---------------------------------------------------------------- internals

    private static bool? ContainsViaInterface<TKey>(object container, TKey key) => container switch
    {
        ICollection<TKey> c => c.Contains(key),
        _ => null,
    };

    private static void Access(object container, string kind, string key, string? indexName, bool? hit)
    {
        Budget();
        if (pending is null) Open(TraceEventKind.Line, CurrentLine, null, null);
        if (pending!.Accesses.Count < 32) pending.Accesses.Add(new TraceAccess(RefOf(container), kind, key, indexName, hit));
    }

    private static void Open(TraceEventKind kind, int line, string? text, bool? result)
    {
        Budget();
        Flush();
        CurrentLine = line;
        if (events.Count >= maxEvents)
        {
            Aborting = true;
            throw new TraceLimitException($"Stopped after {maxEvents} steps. The code may be in an infinite loop, or the input is too large to visualize.");
        }
        pending = new Pending { Kind = kind, Line = line, Text = text, Result = result, Frame = frames.Peek(), Depth = frames.Count - 1 };
    }

    private static void Budget()
    {
        if (++calls > hardLimit || Aborting)
        {
            Aborting = true;
            throw new TraceLimitException("Execution limit reached.");
        }
    }

    private static void Flush()
    {
        if (pending is null) return;
        var p = pending;
        pending = null;
        events.Add(new TraceEvent(events.Count, p.Kind, p.Line, p.Frame.Method, p.Depth, p.Text, p.Result, Snapshot(p.Frame), [.. p.Accesses]));
    }

    /// <summary>Human-readable form of a captured value, e.g. [0, 1] or {2: 0}.</summary>
    public static string Format(TraceValue v) => v.Kind switch
    {
        "array" or "list" or "set" or "stack" or "queue" or "heap" => "[" + string.Join(", ", v.Items ?? []) + (v.Truncated ? ", …" : "") + "]",
        "listnode" => string.Join(" → ", ListValues(v)) + " → null",
        "treenode" => $"tree rooted at {v.Text}",
        "dict" => "{" + string.Join(", ", (v.Entries ?? []).Select(e => $"{e.Key}: {e.Value}")) + (v.Truncated ? ", …" : "") + "}",
        _ => v.Text ?? v.Kind,
    };

    private static List<TraceVar> Snapshot(Frame frame)
    {
        var vars = new List<TraceVar>();
        foreach (var name in frame.Order)
        {
            var value = frame.Vars[name];
            if (name == "this" && value is not null) vars.AddRange(Fields(value));
            else vars.Add(new TraceVar(name, Describe(value)));
        }
        return vars;
    }

    private static IEnumerable<string> ListValues(TraceValue v)
    {
        var byRef = (v.Nodes ?? []).ToDictionary(n => n.Ref);
        var seen = new HashSet<int>();
        for (int r = v.Ref; r != 0 && byRef.TryGetValue(r, out var n); r = n.Next)
        {
            if (!seen.Add(r))
            {
                yield return "(cycle)";
                yield break;
            }
            yield return n.Value;
        }
    }

    private static int RefOf(object o)
    {
        if (refs.TryGetValue(o, out var id)) return (int)id;
        int next = nextRef++;
        refs.Add(o, next);
        return next;
    }

    private static string Text(object? value) => value switch
    {
        null => "null",
        string s => "\"" + (s.Length > 40 ? s[..40] + "…" : s) + "\"",
        Array a when a.Rank == 1 => "[" + string.Join(", ", a.Cast<object?>().Take(12).Select(Text)) + (a.Length > 12 ? ", …" : "") + "]",
        char c => "'" + c + "'",
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ when ShapeOf(value.GetType()) is { Value: { } field } => "node " + Text(field.GetValue(value)),
        _ => value.GetType().Name,
    };

    /// <summary>Converts a runtime value to a serializable description without calling user code.</summary>
    public static TraceValue Describe(object? value)
    {
        switch (value)
        {
            case null:
                return new TraceValue("null", "null");
            case string s:
                return new TraceValue("scalar", Text(s), Ref: RefOf(s), Type: "string");
            case char or bool or Enum:
            case IFormattable when value.GetType().IsPrimitive || value is decimal:
                return new TraceValue("scalar", Text(value), Type: value.GetType().Name);
            case Array arr when arr.Rank == 1:
                return Sequence("array", arr, value, $"{CSharpName(arr.GetType().GetElementType()!)}[]");
            case IDictionary dict:
            {
                var entries = new List<TraceEntry>();
                foreach (DictionaryEntry e in dict)
                {
                    if (entries.Count >= MaxItems) break;
                    entries.Add(new TraceEntry(Text(e.Key), Text(e.Value)));
                }
                return new TraceValue("dict", null, Entries: entries, Ref: RefOf(value), Type: TypeName(value), Truncated: dict.Count > MaxItems);
            }
            case IEnumerable seq when IsKnownCollection(value):
            {
                string kind = TypeBase(value) switch
                {
                    "HashSet" or "SortedSet" => "set",
                    "Stack" => "stack",
                    "Queue" => "queue",
                    _ => "list",
                };
                return Sequence(kind, seq, value, TypeName(value));
            }
            case not null when TypeBase(value) == "PriorityQueue" && value.GetType().Namespace == "System.Collections.Generic":
                return Heap(value);
            default:
                return Linked(value) ?? new TraceValue("object", value.GetType().Name, Ref: RefOf(value), Type: value.GetType().Name);
        }
    }

    // ---------------------------------------------------------------- linked structures & objects

    private sealed record Shape(FieldInfo? Value, FieldInfo? Next, FieldInfo? Left, FieldInfo? Right);

    private static readonly Dictionary<Type, Shape?> shapes = [];

    /// <summary>Recognises list nodes (a field of its own type named next) and tree nodes (left/right).</summary>
    private static Shape? ShapeOf(Type t)
    {
        if (shapes.TryGetValue(t, out var cached)) return cached;
        var fields = t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        FieldInfo? Self(string name) => fields.FirstOrDefault(f => f.FieldType == t && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
        var value = fields.FirstOrDefault(f => f.FieldType.IsPrimitive && f.Name.ToLowerInvariant() is "val" or "value" or "data" or "key");
        var next = Self("next");
        var left = Self("left");
        var right = Self("right");
        Shape? shape = next is not null || left is not null && right is not null ? new Shape(value, next, left, right) : null;
        shapes[t] = shape;
        return shape;
    }

    private static TraceValue? Linked(object root)
    {
        var shape = ShapeOf(root.GetType());
        if (shape is null) return null;
        var nodes = new List<TraceNode>();
        var seen = new HashSet<int>();
        var queue = new Queue<object>();
        queue.Enqueue(root);
        bool truncated = false;
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            int id = RefOf(node);
            if (!seen.Add(id)) continue;
            if (nodes.Count >= MaxItems)
            {
                truncated = true;
                break;
            }
            string text = shape.Value is null ? "•" : Text(shape.Value.GetValue(node));
            if (shape.Next is not null)
            {
                var next = shape.Next.GetValue(node);
                nodes.Add(new TraceNode(id, text, next is null ? 0 : RefOf(next), 0));
                if (next is not null) queue.Enqueue(next);
            }
            else
            {
                var left = shape.Left!.GetValue(node);
                var right = shape.Right!.GetValue(node);
                nodes.Add(new TraceNode(id, text, left is null ? 0 : RefOf(left), right is null ? 0 : RefOf(right)));
                if (left is not null) queue.Enqueue(left);
                if (right is not null) queue.Enqueue(right);
            }
        }
        string kind = shape.Next is not null ? "listnode" : "treenode";
        return new TraceValue(kind, nodes[0].Value, Ref: RefOf(root), Type: root.GetType().Name, Truncated: truncated, Nodes: nodes);
    }

    /// <summary>PriorityQueue contents ordered by priority (BCL property read, no user code runs).</summary>
    private static TraceValue Heap(object pq)
    {
        var unordered = pq.GetType().GetProperty("UnorderedItems")?.GetValue(pq) as IEnumerable;
        var pairs = new List<(object? Element, object? Priority)>();
        foreach (var item in unordered ?? Array.Empty<object>())
        {
            var t = item!.GetType();
            pairs.Add((t.GetField("Item1")?.GetValue(item), t.GetField("Item2")?.GetValue(item)));
            if (pairs.Count >= MaxItems) break;
        }
        pairs.Sort((a, b) => Comparer.Default.Compare(a.Priority, b.Priority));
        var items = pairs.Select(p => Equals(p.Element, p.Priority) ? Text(p.Element) : $"{Text(p.Element)} ({Text(p.Priority)})").ToList();
        return new TraceValue("heap", null, items, Ref: RefOf(pq), Type: TypeName(pq));
    }

    /// <summary>Fields of the current instance, shown like variables (e.g. a heap kept by a class).</summary>
    private static IEnumerable<TraceVar> Fields(object self)
    {
        foreach (var f in self.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            string name = f.Name.StartsWith('<') ? f.Name[1..f.Name.IndexOf('>')] : f.Name;
            yield return new TraceVar("this." + name, Describe(f.GetValue(self)));
        }
    }

    private static TraceValue Sequence(string kind, IEnumerable seq, object owner, string type)
    {
        var items = new List<string>();
        bool truncated = false;
        foreach (var item in seq)
        {
            if (items.Count >= MaxItems)
            {
                truncated = true;
                break;
            }
            items.Add(Text(item));
        }
        return new TraceValue(kind, null, items, Ref: RefOf(owner), Type: type, Truncated: truncated);
    }

    private static bool IsKnownCollection(object value) =>
        value.GetType().Namespace == "System.Collections.Generic" &&
        TypeBase(value) is "List" or "HashSet" or "SortedSet" or "Stack" or "Queue" or "LinkedList";

    private static string TypeBase(object value)
    {
        string n = value.GetType().Name;
        int tick = n.IndexOf('`');
        return tick < 0 ? n : n[..tick];
    }

    private static string TypeName(object value)
    {
        var t = value.GetType();
        if (!t.IsGenericType) return t.Name;
        return TypeBase(value) + "<" + string.Join(", ", t.GetGenericArguments().Select(CSharpName)) + ">";
    }

    private static string CSharpName(Type t) => t switch
    {
        _ when t == typeof(int) => "int",
        _ when t == typeof(long) => "long",
        _ when t == typeof(bool) => "bool",
        _ when t == typeof(string) => "string",
        _ when t == typeof(char) => "char",
        _ when t == typeof(double) => "double",
        _ when t.IsArray => CSharpName(t.GetElementType()!) + "[]",
        _ => t.Name,
    };
}
