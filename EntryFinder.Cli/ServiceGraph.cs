namespace EntryFinder;

public class ServiceGraph
{
    public List<ServiceNode> Services { get; init; } = [];
    public List<MessageFlow> MessageFlows { get; init; } = [];

    public List<MessageFlow> Trace(string messageType)
    {
        return MessageFlows
            .Where(f => f.MessageType.Contains(messageType, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public List<string> GetOrphanMessages()
    {
        return MessageFlows
            .Where(f => f.Consumers.Count == 0 || f.Producers.Count == 0)
            .Select(f => $"{f.MessageType} ({(f.Producers.Count == 0 ? "no producers" : "no consumers")})")
            .ToList();
    }
}

public record ServiceNode
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public List<EntryPoint> EntryPoints { get; init; } = [];
    public List<string> PublishedMessages { get; init; } = [];
    public List<string> ConsumedMessages { get; init; } = [];
}
