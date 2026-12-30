namespace ShinyCommander.Core.Git;

/// <summary>Which half of a history row a graph line crosses.</summary>
public enum GraphPart
{
    /// <summary>From the row's top edge, in lane <c>From</c>, down to its middle - where the commit's dot is - in lane <c>To</c>.</summary>
    Upper,

    /// <summary>From the row's middle, in lane <c>From</c>, down to its bottom edge in lane <c>To</c>.</summary>
    Lower
}

/// <summary>One line of the graph within a row. <see cref="Color"/> is the branch's colour index, kept along its lane.</summary>
public readonly record struct GraphEdge(int From, int To, GraphPart Part, int Color);

/// <summary>
/// The graph beside one commit in the history: the commit's dot in <see cref="Lane"/>, and every line through the row -
/// its branch coming down to it, merges joining it, lines passing by, and the ones leaving for its parents.
/// </summary>
public sealed record GraphRow(int Lane, int Color, IReadOnlyList<GraphEdge> Edges, int Width, bool IsMerge);

/// <summary>
/// Lays out the branch and merge graph for a history listed children-first (git log --topo-order): each commit sits in
/// a lane, its first parent continues that lane (so a branch stays a straight line in one colour) and any other parent
/// is a merge line to that parent's lane, opened if it has none yet. Lines waiting for the same commit meet at it, in
/// the leftmost of their lanes. Lanes don't move once taken, so a line never jumps
/// sideways between rows.
/// </summary>
public static class GitGraph
{
    public static IReadOnlyList<GraphRow> Layout(IReadOnlyList<GitCommit> commits)
    {
        var lanes = new List<string?>();   // the commit each lane is waiting for, downwards
        var colors = new List<int>();
        var nextColor = 0;
        var rows = new List<GraphRow>(commits.Count);

        foreach (var commit in commits)
        {
            var lane = lanes.IndexOf(commit.Sha);
            if (lane < 0)
            {
                // a branch tip: nothing above leads here
                lane = Take(lanes, colors);
                colors[lane] = nextColor++;
            }
            var color = colors[lane];

            var edges = new List<GraphEdge>();
            for (var k = 0; k < lanes.Count; k++)
            {
                if (lanes[k] == commit.Sha)
                {
                    // its branch - and any other waiting for it (merged into it lower down) - come down to the dot
                    edges.Add(new GraphEdge(k, lane, GraphPart.Upper, colors[k]));
                    lanes[k] = null;
                }
                else if (lanes[k] != null)
                {
                    edges.Add(new GraphEdge(k, k, GraphPart.Upper, colors[k]));
                    edges.Add(new GraphEdge(k, k, GraphPart.Lower, colors[k]));
                }
            }

            for (var i = 0; i < commit.Parents.Count; i++)
            {
                var parent = commit.Parents[i];
                // the first parent carries the branch on down its own lane even when another line waits for the same
                // commit - they meet there, so a branch keeps its line and the oldest one ends up on the left
                var existing = i == 0 ? -1 : lanes.IndexOf(parent);
                if (existing >= 0)
                {
                    // another line already goes there: join it
                    edges.Add(new GraphEdge(lane, existing, GraphPart.Lower, colors[existing]));
                }
                else
                {
                    var target = i == 0 && lanes.Count > lane && lanes[lane] == null ? lane : Take(lanes, colors);
                    colors[target] = target == lane ? color : nextColor++;
                    lanes[target] = parent;
                    edges.Add(new GraphEdge(lane, target, GraphPart.Lower, colors[target]));
                }
            }

            var width = Math.Max(lane, edges.Count == 0 ? 0 : edges.Max(x => Math.Max(x.From, x.To))) + 1;
            rows.Add(new GraphRow(lane, color, edges, width, commit.IsMerge));

            while (lanes.Count > 0 && lanes[^1] == null)
            {
                lanes.RemoveAt(lanes.Count - 1);
                colors.RemoveAt(colors.Count - 1);
            }
        }
        return rows;
    }

    // the leftmost free lane, or a new one on the right
    static int Take(List<string?> lanes, List<int> colors)
    {
        var free = lanes.IndexOf(null);
        if (free >= 0)
            return free;
        lanes.Add(null);
        colors.Add(0);
        return lanes.Count - 1;
    }
}
