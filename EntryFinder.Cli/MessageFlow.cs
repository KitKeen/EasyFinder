namespace EntryFinder;

public record MessageFlow
{
    public required string MessageType { get; init; }
    public required List<MessageProducer> Producers { get; init; }
    public required List<MessageConsumer> Consumers { get; init; }
}

public record MessageProducer
{
    public required string ServiceName { get; init; }
    public required string ClassName { get; init; }
    public required string FilePath { get; init; }
    public required string RelativePath { get; init; }
    public required int Line { get; init; }
}

public record MessageConsumer
{
    public required string ServiceName { get; init; }
    public required string ClassName { get; init; }
    public string? Queue { get; init; }
    public required string FilePath { get; init; }
    public required string RelativePath { get; init; }
    public required int Line { get; init; }
}
