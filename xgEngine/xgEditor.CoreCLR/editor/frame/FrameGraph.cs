// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Text;

namespace xgEditor.CoreCLR
{
    // A read-only graph of a Frame snapshot: one node per pass, or per pipeline feature (a view's consecutive passes of
    // one base feature or render feature instance), and an edge from the node that last wrote a resource to each node
    // that reads it or writes it again (attachments are loaded). Each group (view or surface) is a band of rows. Inside a
    // band, a node sits one layer past the deepest node of its band it depends on and keeps the row of a predecessor when
    // it can, so a chain of passes is one straight row. Nodes without links in their band go on rows under the chains,
    // in the column where they run. Edges between bands don't move nodes; they are drawn as merges.
    public sealed class FrameGraph
    {
        public sealed class Node
        {
            public string Key = string.Empty;
            public string Label = string.Empty;
            public string Group = string.Empty;
            public bool IsFeature;
            public bool Timed;
            public float GpuMs;
            public readonly List<int> Passes = new();
            public int Layer;
            public int Row;
        }

        public readonly record struct Edge(int From, int To, string Resources);

        public readonly List<Node> Nodes = new();
        public readonly List<Edge> Edges = new();
        public int Layers;
        public int Rows;

        // passes: indices into the snapshot's passes, in execution order. features: merge passes by pipeline feature.
        public static FrameGraph Build(FrameSnapshot snapshot, IReadOnlyList<int> passes, bool features)
        {
            var graph = new FrameGraph();
            var nodeOf = new Dictionary<int, int>();
            var byKey = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (int index in passes)
            {
                FramePass pass = snapshot.Passes[index];
                string owner = pass.Feature.Length > 0 ? pass.Feature : pass.Name;
                string key = features ? pass.Group + "|" + (pass.IsFeature ? "f" + pass.FeatureId.ToString(CultureInfo.InvariantCulture) : owner) : "p" + index.ToString(CultureInfo.InvariantCulture);
                if (!byKey.TryGetValue(key, out int node))
                {
                    node = graph.Nodes.Count;
                    byKey[key] = node;
                    graph.Nodes.Add(new Node { Key = key, Label = features ? owner : pass.Name, Group = pass.Group, IsFeature = pass.IsFeature });
                }
                Node target = graph.Nodes[node];
                target.Passes.Add(index);
                if (pass.Timed)
                {
                    target.Timed = true;
                    target.GpuMs += pass.GpuMs;
                }
                nodeOf[index] = node;
            }

            var lastWriter = new Dictionary<int, int>();
            var edges = new Dictionary<(int, int), SortedSet<string>>();
            foreach (int index in passes)
            {
                int node = nodeOf[index];
                FramePass pass = snapshot.Passes[index];
                List<FrameAccess> accesses = snapshot.AccessesOf(pass).ToList();
                foreach (FrameAccess access in accesses)
                {
                    if (!lastWriter.TryGetValue(access.Resource, out int from) || from == node)
                        continue;
                    if (!edges.TryGetValue((from, node), out SortedSet<string>? names))
                        edges[(from, node)] = names = new SortedSet<string>(StringComparer.Ordinal);
                    if (access.Resource < snapshot.Resources.Count)
                        names.Add(snapshot.Resources[access.Resource].Name);
                }
                foreach (FrameAccess access in accesses.Where(a => a.Write))
                    lastWriter[access.Resource] = node;
            }
            foreach (var ((from, to), names) in edges.OrderBy(e => e.Key.Item1).ThenBy(e => e.Key.Item2))
                graph.Edges.Add(new Edge(from, to, string.Join(", ", names)));

            graph.Layout();
            return graph;
        }

        private readonly HashSet<(int From, int To)> _chain = new();

        // A chain edge continues its source's row to the next node on that row; it is drawn as a straight line.
        public bool IsChain(Edge edge) => _chain.Contains((edge.From, edge.To));

        private void Layout()
        {
            var inBand = new List<Edge>[Nodes.Count];
            var linked = new bool[Nodes.Count];
            for (int i = 0; i < Nodes.Count; ++i)
                inBand[i] = new List<Edge>();
            foreach (Edge edge in Edges)
            {
                if (Nodes[edge.From].Group != Nodes[edge.To].Group || edge.From >= edge.To)
                    continue;
                inBand[edge.To].Add(edge);
                linked[edge.From] = linked[edge.To] = true;
            }

            int band = 0;
            foreach (IGrouping<string, int> group in Enumerable.Range(0, Nodes.Count).GroupBy(i => Nodes[i].Group))
            {
                int previous = 0;
                int nextLoose = 0;
                foreach (int i in group)
                {
                    Node node = Nodes[i];
                    if (linked[i])
                    {
                        node.Layer = inBand[i].Count == 0 ? 0 : inBand[i].Max(e => Nodes[e.From].Layer + 1);
                        previous = node.Layer;
                    }
                    else
                    {
                        node.Layer = Math.Max(nextLoose, previous);
                        nextLoose = node.Layer + 1;
                    }
                    Layers = Math.Max(Layers, node.Layer + 1);
                }

                var taken = new HashSet<(int Row, int Layer)>();
                var continued = new HashSet<int>();
                int chainRows = 0;
                foreach (int i in group.Where(i => linked[i]))
                {
                    Node node = Nodes[i];
                    int row = -1;
                    foreach (Edge edge in inBand[i].OrderBy(e => node.Layer - Nodes[e.From].Layer).ThenBy(e => e.From))
                    {
                        Node from = Nodes[edge.From];
                        if (continued.Contains(edge.From))
                            continue;
                        bool free = true;
                        for (int layer = from.Layer + 1; layer <= node.Layer && free; ++layer)
                            free = !taken.Contains((from.Row, layer));
                        if (!free)
                            continue;
                        row = from.Row;
                        continued.Add(edge.From);
                        _chain.Add((edge.From, i));
                        for (int layer = from.Layer + 1; layer < node.Layer; ++layer)
                            taken.Add((row, layer));
                        break;
                    }
                    if (row < 0)
                    {
                        row = 0;
                        while (taken.Contains((row, node.Layer)))
                            ++row;
                    }
                    taken.Add((row, node.Layer));
                    node.Row = row;
                    chainRows = Math.Max(chainRows, row + 1);
                }
                int height = chainRows;
                foreach (int i in group.Where(i => !linked[i]))
                {
                    Node node = Nodes[i];
                    int row = chainRows;
                    while (taken.Contains((row, node.Layer)))
                        ++row;
                    taken.Add((row, node.Layer));
                    node.Row = row;
                    height = Math.Max(height, row + 1);
                }
                foreach (int i in group)
                    Nodes[i].Row += band;
                band += Math.Max(height, 1);
            }
            Rows = band;
        }

        // Graphviz DOT: one cluster per group, nodes in execution order, edges labelled with the resources they carry.
        public string ToDot(string title)
        {
            var text = new StringBuilder();
            text.Append("digraph \"").Append(Escape(title)).Append("\" {\n");
            text.Append("  rankdir=LR;\n  node [shape=box, style=\"rounded,filled\", fontname=\"Segoe UI\", fontsize=10];\n");
            text.Append("  edge [fontname=\"Segoe UI\", fontsize=8, color=\"#7a8090\"];\n");
            int cluster = 0;
            foreach (var group in Nodes.Select((node, index) => (node, index)).GroupBy(n => n.node.Group))
            {
                bool named = group.Key.Length > 0;
                if (named)
                    text.Append("  subgraph cluster_").Append(cluster++).Append(" {\n    label=\"").Append(Escape(group.Key)).Append("\";\n    style=rounded;\n");
                foreach (var (node, index) in group)
                {
                    string ms = node.Timed ? "\n" + node.GpuMs.ToString("0.000", CultureInfo.InvariantCulture) + " ms" : string.Empty;
                    text.Append(named ? "    " : "  ").Append('n').Append(index).Append(" [label=\"").Append(Escape(node.Label)).Append(ms)
                        .Append("\", fillcolor=\"").Append(node.IsFeature ? "#f3c99a" : "#bcd6f5").Append("\"];\n");
                }
                if (named)
                    text.Append("  }\n");
            }
            foreach (Edge edge in Edges)
                text.Append("  n").Append(edge.From).Append(" -> n").Append(edge.To).Append(" [label=\"").Append(Escape(edge.Resources)).Append("\"];\n");
            text.Append("}\n");
            return text.ToString();
        }

        private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }
}
