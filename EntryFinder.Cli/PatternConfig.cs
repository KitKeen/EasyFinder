namespace EntryFinder;

public class PatternConfig
{
    public required string Kind { get; set; }
    public required List<string> BaseTypes { get; set; }
    public List<string>? Attributes { get; set; }
}
