namespace EntryFinder;

public record DependencyChain
{
    public required string ClassName { get; init; }
    public required string Kind { get; init; }
    public required string FilePath { get; init; }
    public required string RelativePath { get; init; }
    public required int Line { get; init; }
    public required List<Dependency> Dependencies { get; init; }
}

public record Dependency
{
    public required string TypeName { get; init; }
    public required string ParameterName { get; init; }
    public bool IsResolved { get; init; }
    public string? ResolvedFilePath { get; init; }
    public string? ResolvedRelativePath { get; init; }
    public List<Dependency> SubDependencies { get; init; } = [];
}
