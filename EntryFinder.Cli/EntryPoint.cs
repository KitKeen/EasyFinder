namespace EntryFinder;

public record EntryPoint
{
    public required string Kind { get; init; }
    public required string ClassName { get; init; }
    public string? RequestType { get; init; }
    public string? ResponseType { get; init; }
    public string? Attribute { get; init; }
    public required string FilePath { get; init; }
    public required string RelativePath { get; init; }
    public required int Line { get; init; }
}
