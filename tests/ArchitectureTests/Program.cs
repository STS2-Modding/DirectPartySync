// Checks that the layers depend only in the allowed direction, in the project files and in the shipped DLL.
//   dotnet run --project tests/ArchitectureTests -- <repository folder> <DirectPartySync.dll> [<distribution zip>]
using System.IO.Compression;
using System.Xml.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

if (args.Length is < 2 or > 3) { Console.WriteLine("usage: <repository> <dll> [<zip>]"); return 2; }
string source = Path.Combine(args[0], "src");
int failed = 0;
void Check(bool passed, string what)
{
    Console.WriteLine($"{(passed ? "ok  " : "FAIL")} {what}");
    if (!passed) failed++;
}

const string Root = "DirectPartySync.";
string[] game = ["sts2", "GodotSharp", "0Harmony"];
// Layer: the layers it may use, and the assemblies besides .NET's own.
var layers = new Dictionary<string, (string[] Layers, string[] Assemblies)>
{
    ["Contracts"] = ([], []),
    ["Contracts.Ui"] = (["Contracts"], ["sts2", "GodotSharp"]),
    ["Domain"] = ([], []),
    ["Application"] = (["Contracts", "Domain"], []),
    ["Infrastructure"] = (["Contracts", "Domain", "Application"], [.. game, "Steamworks.NET"]),
    ["Presentation"] = (["Contracts", "Contracts.Ui", "Domain", "Application"], game),
};

// 1. Project files: what each layer can even compile against.
foreach (var (layer, allowed) in layers)
{
    var project = XDocument.Load(Path.Combine(source, Root + layer, Root + layer + ".csproj"));
    var projects = project.Descendants("ProjectReference")
        .Select(item => Path.GetFileNameWithoutExtension(item.Attribute("Include")!.Value.Replace('\\', '/'))[Root.Length..]);
    var assemblies = project.Descendants("Reference").Concat(project.Descendants("PackageReference"))
        .Select(item => item.Attribute("Include")!.Value);
    var extra = projects.Except(allowed.Layers).Concat(assemblies.Except(allowed.Assemblies)).ToArray();
    Check(extra.Length == 0, $"{layer}.csproj references only what the layer may use {string.Join(" ", extra)}");
}

// 2. The shipped DLL: every use of a type, seen from the namespace of the code that uses it.
using var dll = AssemblyDefinition.ReadAssembly(args[1]);
var module = dll.MainModule;
var split = module.AssemblyReferences.Where(reference => reference.Name.StartsWith("DirectPartySync", StringComparison.Ordinal)).ToArray();
Check(split.Length == 0, "the DLL needs no other DirectPartySync assembly");

static TypeDefinition Outer(TypeDefinition type) { while (type.DeclaringType != null) type = type.DeclaringType; return type; }
static bool DotNet(string assembly) => assembly is "mscorlib" or "netstandard" or "System" || assembly.StartsWith("System.", StringComparison.Ordinal);

static IEnumerable<TypeReference> Parts(TypeReference? type)
{
    if (type == null || type is GenericParameter) yield break;
    if (type is GenericInstanceType generic)
        foreach (var part in generic.GenericArguments.SelectMany(Parts)) yield return part;
    if (type is TypeSpecification specification)
    {
        foreach (var part in Parts(specification.ElementType)) yield return part;
        yield break;
    }
    yield return type;
}

static IEnumerable<TypeReference> Of(MethodReference method)
{
    foreach (var type in method.Parameters.Select(parameter => parameter.ParameterType).Append(method.ReturnType)
                 .Append(method.DeclaringType)) yield return type;
    if (method is GenericInstanceMethod generic)
        foreach (var argument in generic.GenericArguments) yield return argument;
}

static IEnumerable<TypeReference> Uses(TypeDefinition type)
{
    var found = new List<TypeReference?> { type.BaseType };
    found.AddRange(type.Interfaces.Select(item => item.InterfaceType));
    found.AddRange(type.Fields.Select(field => field.FieldType));
    found.AddRange(type.Properties.Select(property => property.PropertyType));
    found.AddRange(type.CustomAttributes.Concat(type.Methods.SelectMany(method => method.CustomAttributes))
        .SelectMany(attribute => attribute.ConstructorArguments.Select(argument => argument.Value as TypeReference)
            .Append(attribute.AttributeType)));
    foreach (var method in type.Methods)
    {
        found.AddRange(Of(method));
        if (!method.HasBody) continue;
        found.AddRange(method.Body.Variables.Select(variable => variable.VariableType));
        found.AddRange(method.Body.ExceptionHandlers.Select(handler => handler.CatchType));
        foreach (Instruction step in method.Body.Instructions)
            switch (step.Operand)
            {
                case TypeReference used: found.Add(used); break;
                case MethodReference used: found.AddRange(Of(used)); break;
                case FieldReference used: found.Add(used.FieldType); found.Add(used.DeclaringType); break;
            }
    }
    return found.SelectMany(Parts);
}

var violations = layers.Keys.ToDictionary(layer => layer, _ => new SortedSet<string>(StringComparer.Ordinal));
var counted = layers.Keys.ToDictionary(layer => layer, _ => 0);
foreach (var type in module.GetTypes())
{
    string space = Outer(type).Namespace;
    if (!space.StartsWith(Root, StringComparison.Ordinal) || !layers.TryGetValue(space[Root.Length..], out var allowed)) continue;
    string layer = space[Root.Length..];
    counted[layer]++;
    foreach (var used in Uses(type))
    {
        var outer = used;
        while (outer.DeclaringType != null) outer = outer.DeclaringType;
        bool fine = outer.Scope == module
            // Compiler-made types have no namespace.
            ? outer.Namespace.Length == 0 || outer.Namespace == space ||
              outer.Namespace.StartsWith(Root, StringComparison.Ordinal) && allowed.Layers.Contains(outer.Namespace[Root.Length..])
            : DotNet(outer.Scope.Name) || allowed.Assemblies.Contains(outer.Scope.Name);
        if (!fine) violations[layer].Add($"{type.FullName} -> {outer.FullName}");
    }
}
foreach (var (layer, list) in violations)
{
    Check(counted[layer] > 0 && list.Count == 0, $"{layer}: {counted[layer]} types use only what the layer may use");
    foreach (var line in list.Take(20)) Console.WriteLine("       " + line);
}

var open = module.Types.Where(type => type.IsPublic && type.Namespace != Root + "Contracts" && type.Namespace != Root + "Contracts.Ui")
    .Select(type => type.FullName).ToArray();
Check(open.SequenceEqual(["DirectPartySync.Main"]), $"the only public type outside the plugin API is the entry: {string.Join(" ", open)}");

// 3. The mod folder of the distribution holds one DLL (the recovery tool in tools/ is a separate program).
if (args.Length == 3)
{
    using var zip = ZipFile.OpenRead(args[2]);
    var libraries = zip.Entries.Where(entry => entry.FullName.Replace('\\', '/').StartsWith("DirectPartySync/", StringComparison.Ordinal) &&
            entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        .Select(entry => entry.Name).ToArray();
    Check(libraries.SequenceEqual(["DirectPartySync.dll"]), $"the mod folder holds one DLL: {string.Join(" ", libraries)}");
}

Console.WriteLine(failed == 0 ? "PASS" : $"FAIL: {failed}");
return failed == 0 ? 0 : 1;
