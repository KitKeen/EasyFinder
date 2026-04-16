using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace EntryFinder;

public class DependencyScanner
{
    private readonly ScanOptions _options;
    private Dictionary<string, ClassInfo>? _classIndex;

    public DependencyScanner() : this(new ScanOptions()) { }

    public DependencyScanner(ScanOptions options) => _options = options;

    public DependencyChain? Resolve(string rootPath, string className, int maxDepth = 3)
    {
        var index = GetOrBuildIndex(rootPath);

        if (!index.TryGetValue(className, out var classInfo))
            return null;

        var entryScanner = new EntryPointScanner(_options);
        var entryPoint = entryScanner.Scan(rootPath).FirstOrDefault(e => e.ClassName == className);

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var deps = ResolveDependencies(index, classInfo, visited, maxDepth, 0, rootPath);

        return new DependencyChain
        {
            ClassName = className,
            Kind = entryPoint?.Kind ?? "Class",
            FilePath = classInfo.FilePath,
            RelativePath = Path.GetRelativePath(rootPath, classInfo.FilePath),
            Line = classInfo.Line,
            Dependencies = deps
        };
    }

    public List<DependencyChain> ResolveAll(string rootPath, int maxDepth = 3)
    {
        var entryScanner = new EntryPointScanner(_options);
        var entryPoints = entryScanner.Scan(rootPath);

        return entryPoints
            .Select(ep => Resolve(rootPath, ep.ClassName, maxDepth))
            .Where(dc => dc != null)
            .ToList()!;
    }

    private List<Dependency> ResolveDependencies(
        Dictionary<string, ClassInfo> index,
        ClassInfo classInfo,
        HashSet<string> visited,
        int maxDepth,
        int currentDepth,
        string rootPath)
    {
        if (currentDepth >= maxDepth)
            return [];

        var result = new List<Dependency>();

        foreach (var param in classInfo.ConstructorParams)
        {
            var dep = new Dependency
            {
                TypeName = param.TypeName,
                ParameterName = param.Name,
                IsResolved = false
            };

            // Try to find implementation: IFoo -> Foo, IFooService -> FooService
            var implName = ResolveImplementation(index, param.TypeName);

            if (implName != null && index.TryGetValue(implName, out var implInfo) && visited.Add(implName))
            {
                var subDeps = ResolveDependencies(index, implInfo, visited, maxDepth, currentDepth + 1, rootPath);
                dep = dep with
                {
                    IsResolved = true,
                    ResolvedFilePath = implInfo.FilePath,
                    ResolvedRelativePath = Path.GetRelativePath(rootPath, implInfo.FilePath),
                    SubDependencies = subDeps
                };
            }

            result.Add(dep);
        }

        return result;
    }

    private static string? ResolveImplementation(Dictionary<string, ClassInfo> index, string typeName)
    {
        // Direct match (concrete class injected)
        if (index.ContainsKey(typeName))
            return typeName;

        // IFoo -> Foo
        if (typeName.StartsWith('I') && typeName.Length > 1 && char.IsUpper(typeName[1]))
        {
            var candidate = typeName[1..];
            if (index.ContainsKey(candidate))
                return candidate;
        }

        // IFoo -> look for class that implements IFoo
        foreach (var (name, info) in index)
        {
            if (info.ImplementedInterfaces.Contains(typeName))
                return name;
        }

        return null;
    }

    private Dictionary<string, ClassInfo> GetOrBuildIndex(string rootPath)
    {
        if (_classIndex != null)
            return _classIndex;

        _classIndex = new Dictionary<string, ClassInfo>(StringComparer.Ordinal);

        foreach (var file in EnumerateCsFiles(rootPath))
        {
            try
            {
                var code = File.ReadAllText(file);
                var tree = CSharpSyntaxTree.ParseText(code, path: file);
                var root = tree.GetRoot();

                foreach (var classDecl in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
                {
                    var name = classDecl.Identifier.Text;
                    if (_classIndex.ContainsKey(name))
                        continue; // first wins

                    var ctorParams = ExtractConstructorParams(classDecl);
                    var interfaces = ExtractInterfaces(classDecl);
                    var line = classDecl.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

                    _classIndex[name] = new ClassInfo
                    {
                        Name = name,
                        FilePath = file,
                        Line = line,
                        ConstructorParams = ctorParams,
                        ImplementedInterfaces = interfaces
                    };
                }
            }
            catch
            {
                // skip
            }
        }

        return _classIndex;
    }

    private static List<CtorParam> ExtractConstructorParams(ClassDeclarationSyntax classDecl)
    {
        // Primary constructor parameters (C# 12)
        if (classDecl.ParameterList is { Parameters.Count: > 0 } paramList)
        {
            return paramList.Parameters
                .Where(p => p.Type != null)
                .Select(p => new CtorParam
                {
                    TypeName = GetSimpleTypeName(p.Type!),
                    Name = p.Identifier.Text
                })
                .ToList();
        }

        // Classic constructor - find the one with most parameters
        var constructors = classDecl.Members
            .OfType<ConstructorDeclarationSyntax>()
            .Where(c => c.ParameterList.Parameters.Count > 0)
            .OrderByDescending(c => c.ParameterList.Parameters.Count)
            .FirstOrDefault();

        if (constructors == null)
            return [];

        return constructors.ParameterList.Parameters
            .Where(p => p.Type != null)
            .Select(p => new CtorParam
            {
                TypeName = GetSimpleTypeName(p.Type!),
                Name = p.Identifier.Text
            })
            .ToList();
    }

    private static HashSet<string> ExtractInterfaces(ClassDeclarationSyntax classDecl)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (classDecl.BaseList == null) return result;

        foreach (var baseType in classDecl.BaseList.Types)
        {
            var name = GetSimpleTypeName(baseType.Type);
            if (name.StartsWith('I') && name.Length > 1 && char.IsUpper(name[1]))
                result.Add(name);
        }

        return result;
    }

    private static string GetSimpleTypeName(TypeSyntax type) => type switch
    {
        GenericNameSyntax generic => generic.Identifier.Text,
        SimpleNameSyntax simple => simple.Identifier.Text,
        QualifiedNameSyntax qualified => GetSimpleTypeName(qualified.Right),
        _ => type.ToString()
    };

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

    private record ClassInfo
    {
        public required string Name { get; init; }
        public required string FilePath { get; init; }
        public required int Line { get; init; }
        public required List<CtorParam> ConstructorParams { get; init; }
        public required HashSet<string> ImplementedInterfaces { get; init; }
    }

    private record CtorParam
    {
        public required string TypeName { get; init; }
        public required string Name { get; init; }
    }
}
