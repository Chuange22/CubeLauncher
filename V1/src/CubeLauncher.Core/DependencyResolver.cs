namespace CubeLauncher.Core;

/// <summary>
/// Resolves the required-dependency closure of a project with cycle detection.
/// Optional dependencies are surfaced for the caller to ask the user about;
/// they are never auto-installed.
/// </summary>
public static class DependencyResolver
{
    public sealed record Node(string Id, IReadOnlyList<Dep> Dependencies);
    public sealed record Dep(string Id, bool Required);

    public sealed record Result(
        IReadOnlyList<string> OrderedRequired,
        IReadOnlyList<string> Optional,
        IReadOnlyList<string> Missing,
        IReadOnlyList<(string From, string To)> Cycles);

    public static Result Resolve(string rootId, IReadOnlyDictionary<string, Node> graph)
    {
        var ordered = new List<string>();
        var optional = new List<string>();
        var missing = new List<string>();
        var cycles = new List<(string, string)>();
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // 0=visiting 1=done
        var stack = new Stack<string>();

        void Visit(string id)
        {
            if (state.TryGetValue(id, out var s))
            {
                if (s == 0)
                {
                    // Found a cycle: id is already on the current path.
                    var path = stack.Reverse().SkipWhile(x => !x.Equals(id, StringComparison.OrdinalIgnoreCase)).ToList();
                    var from = path.Count > 0 ? path[^1] : stack.Peek();
                    cycles.Add((from, id));
                }
                return;
            }
            state[id] = 0;
            stack.Push(id);

            if (!graph.TryGetValue(id, out var node))
            {
                if (!string.Equals(id, rootId, StringComparison.OrdinalIgnoreCase))
                    missing.Add(id);
            }
            else
            {
                foreach (var dep in node.Dependencies)
                {
                    if (dep.Required) Visit(dep.Id);
                    else if (!optional.Contains(dep.Id, StringComparer.OrdinalIgnoreCase))
                        optional.Add(dep.Id);
                }
                if (!string.Equals(id, rootId, StringComparison.OrdinalIgnoreCase) &&
                    !ordered.Contains(id, StringComparer.OrdinalIgnoreCase))
                {
                    ordered.Add(id);
                }
            }
            stack.Pop();
            state[id] = 1;
        }

        Visit(rootId);
        return new Result(ordered, optional, missing, cycles);
    }
}
