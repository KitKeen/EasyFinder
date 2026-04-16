using System.Text.Json;
using EntryFinder;

var configPath = Path.Combine(AppContext.BaseDirectory, "config.json");
if (!File.Exists(configPath))
    configPath = Path.Combine(Directory.GetCurrentDirectory(), "config.json");

ScanOptions options;
if (File.Exists(configPath))
{
    var json = File.ReadAllText(configPath);
    var doc = JsonDocument.Parse(json);
    options = new ScanOptions();

    if (doc.RootElement.TryGetProperty("defaultRoot", out var rootProp))
        DefaultRoot = rootProp.GetString() ?? "~/src";
    if (doc.RootElement.TryGetProperty("patterns", out var patternsProp))
        options.Patterns = JsonSerializer.Deserialize<List<PatternConfig>>(patternsProp.GetRawText(),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? ScanOptions.DefaultPatterns();
}
else
{
    options = new ScanOptions();
}

var mermaid = args.Contains("--mermaid");
var filteredArgs = args.Where(a => a != "--mermaid").ToArray();
var command = filteredArgs.Length >= 1 ? filteredArgs[0] : "help";

switch (command)
{
    case "scan":
    {
        var root = ResolvePath(filteredArgs.Skip(1).DefaultIfEmpty(DefaultRoot).ToArray());
        var entries = new EntryPointScanner(options).Scan(root);

        Console.WriteLine($"\nFound {entries.Count} entry points in {root}\n");

        foreach (var group in entries.GroupBy(e => e.Kind).OrderBy(g => g.Key))
        {
            WriteColored($"  [{group.Key}] ({group.Count()})", ConsoleColor.Cyan);
            foreach (var e in group.OrderBy(e => e.ClassName))
                PrintEntry(e);
            Console.WriteLine();
        }
        return 0;
    }
    case "find":
    {
        var query = filteredArgs.Length >= 2 ? filteredArgs[1] : null;
        if (string.IsNullOrWhiteSpace(query))
        {
            Console.Error.WriteLine("Usage: easyfinder find <query> [path]");
            return 1;
        }

        var root = ResolvePath(filteredArgs.Skip(2).DefaultIfEmpty(DefaultRoot).ToArray());
        var matches = new EntryPointScanner(options).Find(root, query);

        if (matches.Count == 0)
        {
            Console.WriteLine($"No entry points matching '{query}'");
            return 0;
        }

        Console.WriteLine($"\n{matches.Count} match(es) for '{query}':\n");
        foreach (var m in matches)
            PrintEntry(m);
        return 0;
    }
    case "graph":
    {
        var root = ResolvePath(filteredArgs.Skip(1).DefaultIfEmpty(DefaultRoot).ToArray());
        Console.WriteLine($"Building service graph from {root}...\n");

        var graph = new MessageFlowScanner(options).BuildGraph(root);

        if (mermaid)
        {
            Console.WriteLine(MermaidExporter.ExportGraph(graph));
            return 0;
        }

        WriteColored($"Services: {graph.Services.Count}", ConsoleColor.Cyan);
        foreach (var svc in graph.Services.OrderBy(s => s.Name))
        {
            Console.Write($"  {svc.Name}");
            WriteColored($"  {svc.EntryPoints.Count} entries, {svc.PublishedMessages.Count} publishes, {svc.ConsumedMessages.Count} consumes", ConsoleColor.DarkGray);
        }

        Console.WriteLine();
        WriteColored($"Message flows: {graph.MessageFlows.Count}", ConsoleColor.Cyan);
        foreach (var flow in graph.MessageFlows.OrderBy(f => f.MessageType))
        {
            var producers = string.Join(", ", flow.Producers.Select(p => p.ServiceName).Distinct());
            var consumers = string.Join(", ", flow.Consumers.Select(c => c.ServiceName).Distinct());
            Console.Write($"  {flow.MessageType}");
            WriteColored($"  [{producers}] -> [{consumers}]", ConsoleColor.DarkGray);
        }

        var orphans = graph.GetOrphanMessages();
        if (orphans.Count > 0)
        {
            Console.WriteLine();
            WriteColored($"Orphan messages: {orphans.Count}", ConsoleColor.Yellow);
            foreach (var o in orphans)
                Console.WriteLine($"  {o}");
        }
        return 0;
    }
    case "trace":
    {
        var query = filteredArgs.Length >= 2 ? filteredArgs[1] : null;
        if (string.IsNullOrWhiteSpace(query))
        {
            Console.Error.WriteLine("Usage: easyfinder trace <message> [path]");
            return 1;
        }

        var root = ResolvePath(filteredArgs.Skip(2).DefaultIfEmpty(DefaultRoot).ToArray());
        var graph = new MessageFlowScanner(options).BuildGraph(root);
        var flows = graph.Trace(query);

        if (flows.Count == 0)
        {
            Console.WriteLine($"No message flows matching '{query}'");
            return 0;
        }

        if (mermaid)
        {
            Console.WriteLine(MermaidExporter.ExportMessageFlow(flows));
            return 0;
        }

        foreach (var flow in flows)
        {
            WriteColored($"\n  {flow.MessageType}", ConsoleColor.Cyan);

            if (flow.Producers.Count > 0)
            {
                WriteColored("    Producers:", ConsoleColor.Green);
                foreach (var p in flow.Producers)
                {
                    Console.Write($"      {p.ServiceName}/{p.ClassName}");
                    WriteColored($"  {p.RelativePath}:{p.Line}", ConsoleColor.DarkGray);
                }
            }
            else
            {
                WriteColored("    Producers: none", ConsoleColor.Yellow);
            }

            if (flow.Consumers.Count > 0)
            {
                WriteColored("    Consumers:", ConsoleColor.Magenta);
                foreach (var c in flow.Consumers)
                {
                    Console.Write($"      {c.ServiceName}/{c.ClassName}");
                    if (c.Queue != null)
                        WriteColored($"  queue={c.Queue}", ConsoleColor.Yellow, newLine: false);
                    WriteColored($"  {c.RelativePath}:{c.Line}", ConsoleColor.DarkGray);
                }
            }
            else
            {
                WriteColored("    Consumers: none", ConsoleColor.Yellow);
            }
        }
        return 0;
    }
    case "deps":
    {
        var className = filteredArgs.Length >= 2 ? filteredArgs[1] : null;
        if (string.IsNullOrWhiteSpace(className))
        {
            Console.Error.WriteLine("Usage: easyfinder deps <ClassName> [path] [depth]");
            return 1;
        }

        var depsParts = filteredArgs.Skip(2).ToArray();
        var depth = depsParts.LastOrDefault() is { } last && int.TryParse(last, out var d) ? d : 3;
        var pathParts = depsParts.Where(p => !int.TryParse(p, out _)).DefaultIfEmpty(DefaultRoot).ToArray();
        var root = ResolvePath(pathParts);

        var depScanner = new DependencyScanner(options);
        var chain = depScanner.Resolve(root, className, depth);

        if (chain == null)
        {
            Console.WriteLine($"Class '{className}' not found");
            return 0;
        }

        if (mermaid)
        {
            Console.WriteLine(MermaidExporter.ExportDependencyTree(chain));
            return 0;
        }

        WriteColored($"\n  [{chain.Kind}] {chain.ClassName}", ConsoleColor.Cyan);
        WriteColored($"  {chain.RelativePath}:{chain.Line}", ConsoleColor.DarkGray);
        Console.WriteLine();
        PrintDependencyTree(chain.Dependencies, "  ");
        return 0;
    }
    default:
        Console.WriteLine("""
            EasyFinder — .NET microservice entry point & message flow scanner

            Usage:
              easyfinder scan [path]              List all entry points
              easyfinder find <query> [path]      Search entry points by name
              easyfinder graph [path]             Build cross-service message graph
              easyfinder trace <message> [path]   Trace message producers & consumers
              easyfinder deps <class> [path] [depth]  Show DI dependency tree

            Path can be specified with spaces instead of slashes:
              easyfinder scan orders             (resolves to ~/src/orders)
              easyfinder find CreateOrder orders
              easyfinder graph
              easyfinder trace OrderCreated orders
              easyfinder deps CreateOrderHandler orders 5
              easyfinder deps CreateOrderHandler ~/src/orders --mermaid
            """);
        return 0;
}

static string ResolvePath(params string[] parts)
{
    var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    var srcRoot = Path.Combine(home, "src");

    // Join all parts into a path
    var combined = Path.Combine(parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray());

    // Expand ~
    if (combined.StartsWith('~'))
        combined = combined.Replace("~", home);

    // If it already exists — use it
    if (Directory.Exists(combined))
        return Path.GetFullPath(combined);

    // Try ~/src/{combined}
    var inSrc = Path.Combine(srcRoot, combined);
    if (Directory.Exists(inSrc))
        return Path.GetFullPath(inSrc);

    // Try joining parts as separate path segments under ~/src
    var joined = Path.Combine([srcRoot, .. parts.Where(p => !string.IsNullOrWhiteSpace(p))]);
    if (Directory.Exists(joined))
        return Path.GetFullPath(joined);

    Console.Error.WriteLine($"Directory not found: {combined}");
    Environment.Exit(1);
    return "";
}

static void PrintEntry(EntryPoint e)
{
    WriteColored($"  [{e.Kind}] ", ConsoleColor.Cyan, newLine: false);
    Console.Write(e.ClassName);
    if (e.RequestType != null)
        WriteColored($"  <{e.RequestType}{(e.ResponseType != null ? $", {e.ResponseType}" : "")}>", ConsoleColor.DarkGray, newLine: false);
    if (e.Attribute != null)
        WriteColored($"  [{e.Attribute}]", ConsoleColor.Yellow, newLine: false);
    WriteColored($"\n    {e.RelativePath}:{e.Line}", ConsoleColor.DarkGray);
}

static void PrintDependencyTree(List<Dependency> deps, string indent)
{
    foreach (var dep in deps)
    {
        var resolved = dep.IsResolved;
        var marker = resolved ? "+" : "-";
        var color = resolved ? ConsoleColor.Green : ConsoleColor.DarkGray;

        WriteColored($"{indent}{marker} ", color, newLine: false);
        WriteColored(dep.TypeName, ConsoleColor.White, newLine: false);
        WriteColored($"  {dep.ParameterName}", ConsoleColor.DarkGray, newLine: false);

        if (dep.ResolvedRelativePath != null)
            WriteColored($"  -> {dep.ResolvedRelativePath}", ConsoleColor.DarkYellow, newLine: false);

        Console.WriteLine();

        if (dep.SubDependencies.Count > 0)
            PrintDependencyTree(dep.SubDependencies, indent + "  ");
    }
}

static void WriteColored(string text, ConsoleColor color, bool newLine = true)
{
    Console.ForegroundColor = color;
    if (newLine) Console.WriteLine(text); else Console.Write(text);
    Console.ResetColor();
}

partial class Program
{
    static string DefaultRoot = "~/src";
}
