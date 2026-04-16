using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace EntryFinder;

public class EntryPointScanner
{
    private readonly ScanOptions _options;

    public EntryPointScanner() : this(new ScanOptions()) { }

    public EntryPointScanner(ScanOptions options) => _options = options;

    public List<EntryPoint> Scan(string rootPath)
    {
        var bag = new System.Collections.Concurrent.ConcurrentBag<EntryPoint>();

        Parallel.ForEach(EnumerateCsFiles(rootPath), file =>
        {
            try
            {
                var code = File.ReadAllText(file);
                var root = CSharpSyntaxTree.ParseText(code, path: file).GetRoot();

                foreach (var classDecl in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
                {
                    var entry = TryMatch(classDecl, file, rootPath);
                    if (entry != null)
                        bag.Add(entry);
                }
            }
            catch
            {
                // skip unparseable files
            }
        });

        return bag.ToList();
    }

    public List<EntryPoint> Find(string rootPath, string query)
    {
        return Scan(rootPath)
            .Where(e => Matches(e, query))
            .ToList();
    }

    private static bool Matches(EntryPoint e, string query) =>
        e.ClassName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        (e.RequestType?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
        (e.ResponseType?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
        (e.Attribute?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);

    private IEnumerable<string> EnumerateCsFiles(string rootPath)
    {
        return Directory.EnumerateFiles(rootPath, "*.cs", SearchOption.AllDirectories)
            .Where(f => !IsExcluded(f));
    }

    private bool IsExcluded(string filePath)
    {
        foreach (var dir in _options.ExcludeDirectories)
        {
            if (filePath.Contains($"/{dir}/") || filePath.Contains($"\\{dir}\\"))
                return true;
        }

        if (_options.ExcludeTests &&
            (filePath.Contains(".Tests/") || filePath.Contains(".Tests\\") ||
             filePath.Contains(".UnitTests/") || filePath.Contains(".UnitTests\\")))
            return true;

        return false;
    }

    private EntryPoint? TryMatch(ClassDeclarationSyntax classDecl, string filePath, string rootPath)
    {
        var baseList = classDecl.BaseList;
        if (baseList == null) return null;

        foreach (var baseType in baseList.Types)
        {
            var baseTypeName = GetBaseTypeName(baseType.Type);
            if (baseTypeName == null) continue;

            var pattern = _options.Patterns.FirstOrDefault(p =>
                p.BaseTypes.Any(bt => baseTypeName.Equals(bt, StringComparison.Ordinal)));

            if (pattern == null) continue;

            var (requestType, responseType) = ExtractGenericArgs(baseType.Type);
            var attribute = ExtractRelevantAttribute(classDecl, pattern);
            var line = classDecl.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

            return new EntryPoint
            {
                Kind = pattern.Kind,
                ClassName = classDecl.Identifier.Text,
                RequestType = requestType,
                ResponseType = responseType,
                Attribute = attribute,
                FilePath = filePath,
                RelativePath = Path.GetRelativePath(rootPath, filePath),
                Line = line
            };
        }

        return null;
    }

    private static string? GetBaseTypeName(TypeSyntax type) => type switch
    {
        GenericNameSyntax generic => generic.Identifier.Text,
        SimpleNameSyntax simple => simple.Identifier.Text,
        QualifiedNameSyntax qualified => GetBaseTypeName(qualified.Right),
        _ => null
    };

    private static (string? Request, string? Response) ExtractGenericArgs(TypeSyntax type)
    {
        if (type is not GenericNameSyntax generic) return (null, null);
        var args = generic.TypeArgumentList.Arguments;
        return args.Count switch
        {
            1 => (args[0].ToString(), null),
            >= 2 => (args[0].ToString(), args[1].ToString()),
            _ => (null, null)
        };
    }

    private static readonly HashSet<string> DefaultAttributeNames =
        ["MessageHandler", "Route", "ApiController", "HttpGet", "HttpPost", "HttpPut", "HttpDelete", "HttpPatch"];

    private static string? ExtractRelevantAttribute(ClassDeclarationSyntax classDecl, PatternConfig pattern)
    {
        var targetNames = pattern.Attributes != null && pattern.Attributes.Count > 0
            ? new HashSet<string>(pattern.Attributes)
            : DefaultAttributeNames;

        foreach (var attrList in classDecl.AttributeLists)
        {
            foreach (var attr in attrList.Attributes)
            {
                var name = attr.Name.ToString();
                if (targetNames.Contains(name))
                {
                    var args = attr.ArgumentList?.ToString();
                    return args != null ? $"{name}{args}" : name;
                }
            }
        }

        return null;
    }
}
