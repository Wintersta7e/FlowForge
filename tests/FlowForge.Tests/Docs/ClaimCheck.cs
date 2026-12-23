using FlowForge.Core.Pipeline;
using FluentAssertions;
using Xunit.Abstractions;

namespace FlowForge.Tests.Docs;

/// <summary>
/// Shared helpers for the tests that compare a published document with the code that owns each value.
/// Mismatches are written as <c>&lt;repo-relative path&gt;:&lt;line&gt;: &lt;what&gt;</c>.
/// </summary>
internal static class ClaimCheck
{
    private const string ChainSeparator = " → ";

    /// <summary>
    /// Prints <c>[claims] &lt;slug&gt; scanned=&lt;n&gt; mismatches=&lt;m&gt;</c> and each mismatch, then fails when
    /// nothing was scanned, fewer than <paramref name="floor"/> items were scanned, or any mismatch exists.
    /// </summary>
    internal static void Report(ITestOutputHelper output, string slug, int scanned, int floor, IReadOnlyCollection<string> mismatches)
    {
        output.WriteLine($"[claims] {slug} scanned={scanned} mismatches={mismatches.Count}");
        foreach (string mismatch in mismatches)
        {
            output.WriteLine(mismatch);
        }

        scanned.Should().BeGreaterThan(0, "the {0} check must find something to compare", slug);
        scanned.Should().BeGreaterThanOrEqualTo(floor, "the {0} check scans at least {1} items", slug, floor);
        mismatches.Should().BeEmpty("each document line must match its owner:{0}{1}", Environment.NewLine, string.Join(Environment.NewLine, mismatches));
    }

    /// <summary>
    /// Returns the lines strictly between the first line equal to <paramref name="startMarker"/> and the next line
    /// equal to <paramref name="endMarker"/> (both compared trimmed), with the start marker's 1-based line number,
    /// so body line <c>i</c> is document line <c>StartLine + 1 + i</c>. Returns null when either marker is absent.
    /// </summary>
    internal static (int StartLine, IReadOnlyList<string> Body)? Section(IReadOnlyList<string> lines, string startMarker, string endMarker)
    {
        int start = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            if (string.Equals(lines[i].Trim(), startMarker, StringComparison.Ordinal))
            {
                start = i;
                break;
            }
        }

        if (start < 0)
        {
            return null;
        }

        for (int end = start + 1; end < lines.Count; end++)
        {
            if (string.Equals(lines[end].Trim(), endMarker, StringComparison.Ordinal))
            {
                return (start + 1, lines.Skip(start + 1).Take(end - start - 1).ToList());
            }
        }

        return null;
    }

    /// <summary>
    /// Returns every path from a node without inputs to a node without outputs, as display names joined by
    /// <see cref="ChainSeparator"/>: one chain per branch. A path that runs into a cycle is left out.
    /// </summary>
    internal static List<string> BranchChains(PipelineGraph graph, Func<string, string> displayName)
    {
        List<string> chains = [];
        foreach (NodeDefinition node in graph.Nodes.Where(n => graph.Connections.All(c => c.ToNode != n.Id)))
        {
            Walk(node, []);
        }

        return chains;

        void Walk(NodeDefinition node, List<NodeDefinition> before)
        {
            if (before.Contains(node))
            {
                return;
            }

            List<NodeDefinition> path = [.. before, node];
            var next = graph.Connections.Where(c => c.FromNode == node.Id).ToList();
            if (next.Count == 0)
            {
                chains.Add(string.Join(ChainSeparator, path.Select(n => displayName(n.TypeKey))));
            }

            foreach (Connection connection in next)
            {
                Walk(graph.Nodes.Single(n => n.Id == connection.ToNode), path);
            }
        }
    }
}
