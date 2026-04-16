using System.Text;

namespace EntryFinder;

public static class MermaidExporter
{
    public static string ExportGraph(ServiceGraph graph)
    {
        var sb = new StringBuilder();
        sb.AppendLine("graph LR");

        var serviceIds = new Dictionary<string, string>();
        var id = 0;

        foreach (var svc in graph.Services.Where(s => s.EntryPoints.Count > 0))
        {
            var svcId = $"S{id++}";
            serviceIds[svc.Name] = svcId;
            sb.AppendLine($"    {svcId}[\"<b>{svc.Name}</b><br/>{svc.EntryPoints.Count} entries\"]");
        }

        sb.AppendLine();

        foreach (var flow in graph.MessageFlows)
        {
            var producers = flow.Producers.Select(p => p.ServiceName).Distinct().ToList();
            var consumers = flow.Consumers.Select(c => c.ServiceName).Distinct().ToList();

            foreach (var prod in producers)
            {
                foreach (var cons in consumers)
                {
                    if (prod == cons) continue;
                    if (!serviceIds.ContainsKey(prod) || !serviceIds.ContainsKey(cons)) continue;

                    var label = Sanitize(flow.MessageType);
                    sb.AppendLine($"    {serviceIds[prod]} -->|\"{label}\"| {serviceIds[cons]}");
                }
            }
        }

        return sb.ToString();
    }

    public static string ExportDependencyTree(DependencyChain chain)
    {
        var sb = new StringBuilder();
        sb.AppendLine("graph TD");

        var id = 0;
        var rootId = $"N{id++}";
        sb.AppendLine($"    {rootId}[\"{chain.ClassName}\"]");
        sb.AppendLine($"    style {rootId} fill:#0d6efd,color:#fff");

        BuildDepTree(sb, chain.Dependencies, rootId, ref id);

        return sb.ToString();
    }

    public static string ExportMessageFlow(List<MessageFlow> flows)
    {
        var sb = new StringBuilder();
        sb.AppendLine("graph LR");

        var id = 0;

        foreach (var flow in flows)
        {
            var msgId = $"M{id++}";
            sb.AppendLine($"    {msgId}{{\"{Sanitize(flow.MessageType)}\"}}");
            sb.AppendLine($"    style {msgId} fill:#ffc107,color:#000");

            foreach (var p in flow.Producers)
            {
                var pId = $"P{id++}";
                sb.AppendLine($"    {pId}[\"{p.ServiceName}/{p.ClassName}\"]");
                sb.AppendLine($"    {pId} -->|publish| {msgId}");
                sb.AppendLine($"    style {pId} fill:#198754,color:#fff");
            }

            foreach (var c in flow.Consumers)
            {
                var cId = $"C{id++}";
                var label = c.Queue != null ? $"{c.ServiceName}/{c.ClassName}<br/>queue={c.Queue}" : $"{c.ServiceName}/{c.ClassName}";
                sb.AppendLine($"    {cId}[\"{label}\"]");
                sb.AppendLine($"    {msgId} -->|consume| {cId}");
                sb.AppendLine($"    style {cId} fill:#6f42c1,color:#fff");
            }

            if (flow.Producers.Count == 0)
            {
                var unknownId = $"U{id++}";
                sb.AppendLine($"    {unknownId}(\"external\")");
                sb.AppendLine($"    {unknownId} -.->|publish| {msgId}");
            }

            if (flow.Consumers.Count == 0)
            {
                var unknownId = $"U{id++}";
                sb.AppendLine($"    {msgId} -.->|consume| {unknownId}(\"external\")");
            }
        }

        return sb.ToString();
    }

    private static void BuildDepTree(StringBuilder sb, List<Dependency> deps, string parentId, ref int id)
    {
        foreach (var dep in deps)
        {
            var nodeId = $"N{id++}";
            var label = dep.IsResolved ? dep.TypeName : $"{dep.TypeName}";
            sb.AppendLine($"    {nodeId}[\"{label}\"]");

            if (dep.IsResolved)
            {
                sb.AppendLine($"    {parentId} --> {nodeId}");
                sb.AppendLine($"    style {nodeId} fill:#198754,color:#fff");
            }
            else
            {
                sb.AppendLine($"    {parentId} -.-> {nodeId}");
                sb.AppendLine($"    style {nodeId} fill:#6c757d,color:#fff");
            }

            if (dep.SubDependencies.Count > 0)
                BuildDepTree(sb, dep.SubDependencies, nodeId, ref id);
        }
    }

    private static string Sanitize(string text) => text.Replace("\"", "'");
}
