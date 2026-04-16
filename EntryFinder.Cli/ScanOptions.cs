namespace EntryFinder;

public class ScanOptions
{
    public List<PatternConfig> Patterns { get; set; } = DefaultPatterns();

    public List<string> ExcludeDirectories { get; set; } = ["bin", "obj", ".git"];

    public bool ExcludeTests { get; set; } = true;

    public static List<PatternConfig> DefaultPatterns() =>
    [
        new() { Kind = "Handler", BaseTypes = ["RequestHandler", "InternalRequestHandler"] },
        new() { Kind = "MessageHandler", BaseTypes = ["MessageHandler"] },
        new() { Kind = "Controller", BaseTypes = ["Controller", "ControllerBase", "ApiController"] },
        new() { Kind = "GrpcService", BaseTypes = ["GrpcService"] },
    ];
}
