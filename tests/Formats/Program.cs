// What the shipped DLL writes to disk or sends to others, read from its metadata and IL, so that a change of
// structure can show that no format moved.
//   dotnet run --project tests/Formats -- <DirectPartySync.dll>            compare with baseline.txt
//   dotnet run --project tests/Formats -- <DirectPartySync.dll> --write    make a new baseline
// Namespaces and class names are left out on purpose: they are not part of any format.
using Mono.Cecil;
using Mono.Cecil.Cil;

if (args.Length is 0 or > 2) { Console.WriteLine("usage: <dll> [--write]"); return 2; }
using var assembly = AssemblyDefinition.ReadAssembly(args[0]);
var types = assembly.MainModule.GetTypes()
    // The vendored Better Mod Menu is not moved and not ours; compiler output carries no format of its own.
    .Where(type => !Root(type).Namespace.StartsWith("BetterModMenu", StringComparison.Ordinal))
    .ToArray();
var own = types.ToDictionary(type => type.FullName);

var serialized = new SortedSet<string>(StringComparer.Ordinal);
var seen = new HashSet<string>();
var queue = new Queue<TypeDefinition>();
var literals = new SortedSet<string>(StringComparer.Ordinal);
foreach (var method in types.SelectMany(type => type.Methods).Where(method => method.HasBody))
    foreach (var step in method.Body.Instructions)
    {
        if (step.OpCode == OpCodes.Ldstr) literals.Add("string " + Escape((string)step.Operand));
        if (step.Operand is GenericInstanceMethod call && call.DeclaringType.FullName == "System.Text.Json.JsonSerializer")
            foreach (var argument in call.GenericArguments) Visit(argument);
        // Attribute arguments and defaults of records are covered by the shapes below.
    }
foreach (var type in types)
    foreach (var attribute in type.CustomAttributes)
        foreach (var argument in attribute.ConstructorArguments)
            if (argument.Value is string text) literals.Add("string " + Escape(text));

while (queue.TryDequeue(out var type))
{
    var members = type.Properties.Where(property => property.GetMethod is { IsStatic: false, IsPublic: true })
        .Select(property => $"{property.Name}:{Short(property.PropertyType)}").Order(StringComparer.Ordinal);
    serialized.Add($"shape {type.Name} {{ {string.Join(", ", members)} }}");
    foreach (var property in type.Properties) Visit(property.PropertyType);
}

var constants = types.Where(type => !type.IsEnum).SelectMany(type => type.Fields)
    .Where(field => field.HasConstant)
    .Select(field => $"const {field.Name} = {Escape(Convert.ToString(field.Constant, System.Globalization.CultureInfo.InvariantCulture) ?? "null")}")
    .Order(StringComparer.Ordinal);
var enums = types.Where(type => type.IsEnum).Select(type => $"enum {type.Name} {{ " + string.Join(", ",
    type.Fields.Where(field => field.HasConstant).Select(field => $"{field.Name}={field.Constant}")) + " }")
    .Order(StringComparer.Ordinal);

var lines = serialized.Concat(enums).Concat(constants).Concat(literals).ToArray();
string baseline = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "baseline.txt");
if (args is [_, "--write"])
{
    File.WriteAllText(baseline, string.Join("\n", lines) + "\n");
    Console.WriteLine($"wrote {lines.Length} lines");
    return 0;
}
var expected = File.ReadAllLines(baseline);
var gone = Subtract(expected, lines);
var added = Subtract(lines, expected);
foreach (string line in gone) Console.WriteLine("- " + line);
foreach (string line in added) Console.WriteLine("+ " + line);
Console.WriteLine(gone.Count + added.Count == 0 ? $"PASS {lines.Length} lines unchanged" : $"DIFFERENT: {gone.Count} gone, {added.Count} new");
return gone.Count + added.Count == 0 ? 0 : 1;

// Keeps repeats: two constants with one name and value in different classes are two lines.
static List<string> Subtract(IEnumerable<string> from, IEnumerable<string> what)
{
    var left = what.GroupBy(line => line).ToDictionary(group => group.Key, group => group.Count());
    return from.Where(line => { if (left.GetValueOrDefault(line) == 0) return true; left[line]--; return false; }).ToList();
}

void Visit(TypeReference reference)
{
    if (reference is GenericInstanceType generic) foreach (var argument in generic.GenericArguments) Visit(argument);
    if (reference is ArrayType array) Visit(array.ElementType);
    if (own.TryGetValue(reference.FullName, out var type) && !type.IsEnum && seen.Add(type.FullName)) queue.Enqueue(type);
}

static TypeDefinition Root(TypeDefinition type) => type.DeclaringType is { } outer ? Root(outer) : type;
static string Short(TypeReference type) => type switch
{
    GenericInstanceType generic => $"{generic.Name.Split('`')[0]}<{string.Join(",", generic.GenericArguments.Select(Short))}>",
    ArrayType array => Short(array.ElementType) + "[]",
    _ => type.Name
};
static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\r", "\\r");
