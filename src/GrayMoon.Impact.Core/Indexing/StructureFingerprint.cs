using System.Security.Cryptography;
using System.Text;
using GrayMoon.Impact.Core.Selection.FineGrained;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace GrayMoon.Impact.Core.Indexing;

internal sealed record InitializerObservation(string Hash, bool Referenced);

/// <summary>Distinguish metadata/behavioral wiring from changes to literal-only
/// string initialization. The latter is observable data, not an ignored type.
/// Keep its full value hash and widen to historical consumers on change.</summary>
internal sealed class StructureFingerprint
{
    private readonly Dictionary<string, string> _strict = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _original = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _initializers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _referenced = new(StringComparer.Ordinal);
    private readonly List<string> _errors = [];
    internal IReadOnlyDictionary<string, string> Entries => _strict;
    internal IReadOnlyDictionary<string, string> OriginalEntries => _original;
    internal IReadOnlyList<string> Errors => _errors;
    internal Dictionary<string, InitializerObservation> Initializers => _initializers.ToDictionary(
        p => p.Key, p => new InitializerObservation(p.Value, _referenced.Contains(p.Key)), StringComparer.Ordinal);
    internal string Signature => _errors.Count != 0 ? "" : Hash(string.Join("\n",
        _strict.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)));

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal void Observe(ModuleDefinition module, TypeDefinition[] types)
    {
        var assembly = module.Assembly.Name.Name;
        foreach (var type in types)
        {
            var current = assembly + "!" + type.FullName;
            try
            {
                var shape = AssemblyImpact.ShapeHash(type);
                _strict.Add("type:" + current, shape);
                _original.Add("type:" + current, shape);
                var owner = RecordingGroups.Key(type);
                foreach (var method in type.Methods.Where(m => m.HasBody))
                {
                    foreach (var instruction in method.Body.Instructions)
                    {
                        var target = instruction.Operand switch
                        {
                            FieldReference field => field.DeclaringType,
                            MethodReference call => call.DeclaringType,
                            TypeReference reference => reference,
                            _ => null,
                        };
                        if (target is not null && target.GetElementType() is not GenericParameter &&
                            target.Module is not null && RecordingGroups.Key(target) is { } group && group != owner)
                            _referenced.Add(group);
                    }
                    if (!(method.IsConstructor && method.IsStatic) &&
                        !method.Body.Instructions.Any(i => i.Operand is MethodReference call && IsDynamicWiring(call)))
                        continue;
                    var key = "body:" + assembly + "!" + method.FullName;
                    var body = AssemblyImpact.BodyHash(method);
                    _original.Add(key, body);
                    if (IsLiteralStringInitializer(method))
                    {
                        // Preserve exact assignment order, destinations and
                        // opcodes; ONLY string operands are moved to the
                        // separately compared observable value signature.
                        _strict.Add(key, AssemblyImpact.BodyHash(method, _ => ""));
                        _initializers.Add(owner, body);
                    }
                    else _strict.Add(key, body);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArgumentException or AssemblyResolutionException)
            {
                _errors.Add(current + ": " + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }

    internal static bool IsLiteralStringInitializer(MethodDefinition method)
    {
        if (!method.HasBody || !method.IsConstructor || !method.IsStatic || method.Body.HasExceptionHandlers ||
            method.Body.HasVariables) return false;
        var instructions = method.Body.Instructions.Where(i => i.OpCode.Code != Code.Nop).ToArray();
        if (instructions.Length < 3 || instructions[^1].OpCode.Code != Code.Ret ||
            (instructions.Length - 1) % 2 != 0) return false;
        var fields = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < instructions.Length - 1; i += 2)
        {
            if (instructions[i].OpCode.Code != Code.Ldstr || instructions[i + 1].OpCode.Code != Code.Stsfld ||
                instructions[i + 1].Operand is not FieldReference field ||
                field.FieldType.FullName != "System.String" ||
                RecordingGroups.Key(field.DeclaringType) != RecordingGroups.Key(method.DeclaringType) ||
                !fields.Add(field.FullName)) return false;
        }
        return true;
    }

    private static bool IsDynamicWiring(MethodReference call)
    {
        var type = call.DeclaringType.FullName;
        return type.StartsWith("Microsoft.Extensions.DependencyInjection.", StringComparison.Ordinal) ||
            type == "System.Activator" || type == "System.IServiceProvider" ||
            type.StartsWith("System.Reflection.Emit.", StringComparison.Ordinal) ||
            type == "System.Reflection.Assembly" && call.Name.StartsWith("Load", StringComparison.Ordinal);
    }

    internal static string[] Differences(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after) =>
        before.Keys.Union(after.Keys, StringComparer.Ordinal).Where(key =>
            before.GetValueOrDefault(key) != after.GetValueOrDefault(key)).Order(StringComparer.Ordinal).ToArray();
}
