using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace EntryFinder;

public class MessageFlowScanner
{
    private readonly ScanOptions _options;

    public MessageFlowScanner() : this(new ScanOptions()) { }

    public MessageFlowScanner(ScanOptions options) => _options = options;

    public ServiceGraph BuildGraph(string rootPath)
    {
        var serviceDirs = DetectServiceDirectories(rootPath);
        var graph = new ServiceGraph();

        var allProducers = new System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Concurrent.ConcurrentBag<MessageProducer>>();
        var allConsumers = new System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Concurrent.ConcurrentBag<MessageConsumer>>();
        var serviceNodes = new System.Collections.Concurrent.ConcurrentBag<ServiceNode>();

        Parallel.ForEach(serviceDirs, serviceDir =>
        {
            var serviceName = Path.GetFileName(serviceDir);
            var entryScanner = new EntryPointScanner(_options);
            var entryPoints = entryScanner.Scan(serviceDir);

            var producers = ScanProducers(serviceDir, serviceName);
            var consumers = ExtractConsumers(entryPoints, serviceName);

            foreach (var (msgType, producerList) in producers)
            {
                var bag = allProducers.GetOrAdd(msgType, _ => []);
                foreach (var p in producerList) bag.Add(p);
            }

            foreach (var (msgType, consumer) in consumers)
                allConsumers.GetOrAdd(msgType, _ => []).Add(consumer);

            serviceNodes.Add(new ServiceNode
            {
                Name = serviceName,
                Path = serviceDir,
                EntryPoints = entryPoints,
                PublishedMessages = producers.Keys.ToList(),
                ConsumedMessages = consumers.Select(c => c.MessageType).Distinct().ToList()
            });
        });

        graph.Services.AddRange(serviceNodes);

        var allMessageTypes = allProducers.Keys.Union(allConsumers.Keys).Distinct();
        foreach (var msgType in allMessageTypes)
        {
            graph.MessageFlows.Add(new MessageFlow
            {
                MessageType = msgType,
                Producers = allProducers.GetValueOrDefault(msgType, []).ToList(),
                Consumers = allConsumers.GetValueOrDefault(msgType, []).ToList()
            });
        }

        return graph;
    }

    private Dictionary<string, List<MessageProducer>> ScanProducers(string serviceDir, string serviceName)
    {
        var result = new Dictionary<string, List<MessageProducer>>();

        foreach (var file in EnumerateCsFiles(serviceDir))
        {
            try
            {
                var code = File.ReadAllText(file);
                if (!code.Contains("PublishAsync") && !code.Contains("Publish("))
                    continue;

                var tree = CSharpSyntaxTree.ParseText(code, path: file);
                var root = tree.GetRoot();

                foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    var methodName = GetMethodName(invocation);
                    if (methodName is not ("PublishAsync" or "Publish"))
                        continue;

                    var messageType = ExtractPublishedMessageType(invocation);
                    if (messageType == null) continue;

                    var line = invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

                    var containingClass = invocation.Ancestors()
                        .OfType<ClassDeclarationSyntax>().FirstOrDefault()?.Identifier.Text ?? "Unknown";

                    if (!result.ContainsKey(messageType))
                        result[messageType] = [];

                    result[messageType].Add(new MessageProducer
                    {
                        ServiceName = serviceName,
                        ClassName = containingClass,
                        FilePath = file,
                        RelativePath = Path.GetRelativePath(serviceDir, file),
                        Line = line
                    });
                }
            }
            catch
            {
                // skip
            }
        }

        return result;
    }

    private static List<(string MessageType, MessageConsumer Consumer)> ExtractConsumers(
        List<EntryPoint> entryPoints, string serviceName)
    {
        return entryPoints
            .Where(e => e.Kind is "MessageHandler" && e.RequestType != null)
            .Select(e => (
                MessageType: e.RequestType!,
                Consumer: new MessageConsumer
                {
                    ServiceName = serviceName,
                    ClassName = e.ClassName,
                    Queue = ExtractQueueFromAttribute(e.Attribute),
                    FilePath = e.FilePath,
                    RelativePath = e.RelativePath,
                    Line = e.Line
                }))
            .ToList();
    }

    private static string? ExtractQueueFromAttribute(string? attribute)
    {
        if (attribute == null) return null;

        // Parse "MessageHandler(EQueue.CashBack, RetryCount = 3, ...)" or "MessageHandler(Queue = EQueue.X)"
        var start = attribute.IndexOf('(');
        if (start < 0) return null;
        var end = attribute.LastIndexOf(')');
        if (end <= start) return null;

        var argsText = attribute[(start + 1)..end];
        var parts = SplitAttributeArgs(argsText);

        // Look for named argument first: Queue = X
        foreach (var part in parts)
        {
            var trimmed = part.Trim();
            if (trimmed.StartsWith("Queue", StringComparison.OrdinalIgnoreCase) && trimmed.Contains('='))
                return trimmed[(trimmed.IndexOf('=') + 1)..].Trim();
        }

        // Fall back to first positional argument (conventional: first arg is the queue)
        if (parts.Count > 0)
        {
            var first = parts[0].Trim();
            if (!first.Contains('=')) // skip if it's a named arg like "RetryCount = 5"
                return first;
        }

        return null;
    }

    private static List<string> SplitAttributeArgs(string argsText)
    {
        var result = new List<string>();
        var depth = 0;
        var start = 0;

        for (var i = 0; i < argsText.Length; i++)
        {
            switch (argsText[i])
            {
                case '(' or '[' or '{': depth++; break;
                case ')' or ']' or '}': depth--; break;
                case ',' when depth == 0:
                    result.Add(argsText[start..i]);
                    start = i + 1;
                    break;
            }
        }

        if (start < argsText.Length)
            result.Add(argsText[start..]);

        return result;
    }

    private static string? GetMethodName(InvocationExpressionSyntax invocation) => invocation.Expression switch
    {
        MemberAccessExpressionSyntax member => member.Name.Identifier.Text,
        IdentifierNameSyntax identifier => identifier.Identifier.Text,
        _ => null
    };

    private static string? ExtractPublishedMessageType(InvocationExpressionSyntax invocation)
    {
        var args = invocation.ArgumentList.Arguments;
        if (args.Count > 0)
        {
            var firstArg = args[0].Expression;

            // Pattern 1: PublishAsync(new SomeMessage { ... })
            if (firstArg is ObjectCreationExpressionSyntax creation)
                return GetTypeName(creation.Type);

            // Pattern 2: var msg = new SomeMessage(); ... PublishAsync(msg)
            if (firstArg is IdentifierNameSyntax identifier)
            {
                var resolved = ResolveVariableType(invocation, identifier.Identifier.Text);
                if (resolved != null) return resolved;
            }

            // implicit new: new() { ... } — can't determine type
            if (firstArg is ImplicitObjectCreationExpressionSyntax)
                return null;
        }

        // Pattern 3: PublishAsync<SomeMessage>(...)
        if (invocation.Expression is MemberAccessExpressionSyntax
            {
                Name: GenericNameSyntax { TypeArgumentList.Arguments.Count: > 0 } generic
            })
        {
            return generic.TypeArgumentList.Arguments[0].ToString();
        }

        return null;
    }

    private static string? ResolveVariableType(SyntaxNode context, string variableName)
    {
        // Walk up to the containing method/block and look for variable declaration
        var method = context.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()
            ?? (SyntaxNode?)context.Ancestors().OfType<BlockSyntax>().FirstOrDefault();
        if (method == null) return null;

        // Find: var msg = new SomeMessage { ... }; or SomeMessage msg = new(...);
        foreach (var declaration in method.DescendantNodes().OfType<VariableDeclaratorSyntax>())
        {
            if (declaration.Identifier.Text != variableName) continue;

            // var msg = new SomeMessage(...)
            if (declaration.Initializer?.Value is ObjectCreationExpressionSyntax objCreation)
                return GetTypeName(objCreation.Type);

            // SomeMessage msg = new(...)  — get type from declaration
            if (declaration.Initializer?.Value is ImplicitObjectCreationExpressionSyntax
                && declaration.Parent is VariableDeclarationSyntax varDecl)
                return GetTypeName(varDecl.Type);

            // SomeMessage msg = something — get type from declaration
            if (declaration.Parent is VariableDeclarationSyntax varDecl2
                && varDecl2.Type is not PredefinedTypeSyntax) // skip int, string etc
            {
                var typeName = GetTypeName(varDecl2.Type);
                if (typeName != "var") return typeName;
            }
        }

        return null;
    }

    private static string? GetTypeName(TypeSyntax type) => type switch
    {
        SimpleNameSyntax simple => simple.Identifier.Text,
        QualifiedNameSyntax qualified => GetTypeName(qualified.Right),
        _ => type.ToString()
    };

    private List<string> DetectServiceDirectories(string rootPath)
    {
        // Each directory in rootPath that contains .csproj files is a service
        var dirs = new List<string>();

        // If rootPath itself has .cs files directly (or src/ subfolder), treat it as a single service
        if (Directory.EnumerateFiles(rootPath, "*.csproj", SearchOption.TopDirectoryOnly).Any())
        {
            dirs.Add(rootPath);
            return dirs;
        }

        // Look for subdirectories that are git repos or contain .csproj
        foreach (var subDir in Directory.EnumerateDirectories(rootPath))
        {
            var dirName = Path.GetFileName(subDir);
            if (dirName.StartsWith('.')) continue;

            if (Directory.EnumerateFiles(subDir, "*.csproj", SearchOption.AllDirectories).Any())
                dirs.Add(subDir);
        }

        return dirs;
    }

    private IEnumerable<string> EnumerateCsFiles(string rootPath)
    {
        return Directory.EnumerateFiles(rootPath, "*.cs", SearchOption.AllDirectories)
            .Where(f =>
            {
                foreach (var dir in _options.ExcludeDirectories)
                {
                    if (f.Contains($"/{dir}/") || f.Contains($"\\{dir}\\"))
                        return false;
                }

                if (_options.ExcludeTests &&
                    (f.Contains(".Tests/") || f.Contains(".Tests\\") ||
                     f.Contains(".UnitTests/") || f.Contains(".UnitTests\\")))
                    return false;

                return true;
            });
    }
}
