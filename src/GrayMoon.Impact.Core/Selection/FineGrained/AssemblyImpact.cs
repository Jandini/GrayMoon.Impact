using System.Security.Cryptography;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace GrayMoon.Impact.Core.Selection.FineGrained;

/// <summary>
/// In-process IL dependency index. Inspired by TestTrace's normalized IL hashes and reverse graph,
/// with conservative structural-change fallback and dynamic-boundary widening (dotnet-tia).
/// No target assembly is loaded into the CLR.
/// </summary>
internal sealed class AssemblyImpact
{
    internal sealed record Test(string Name, string Key, bool Theory);
    internal sealed record Snapshot(
        Dictionary<string, string> Bodies, Dictionary<string, string> Shapes,
        Dictionary<string, HashSet<string>> Reverse, Dictionary<string, Test> Tests,
        HashSet<string> Uncertain, Dictionary<string, string> OtherFiles)
    {
        public HashSet<string> ResourceReaders { get; init; } = new(StringComparer.Ordinal);
    }

    internal sealed record Selection(IReadOnlyList<Test> Tests, int ChangedMethods, int WidenedMethods);

    private static string Key(MethodReference method) =>
        (method.DeclaringType.Scope?.Name ?? "") + "!" + method.FullName;

    private static string DefinitionKey(MethodDefinition method) =>
        method.Module.Assembly.Name.Name + "!" + method.FullName;

    private static string TypeKey(TypeDefinition type) =>
        type.Module.Assembly.Name.Name + "!" + type.FullName;

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal static string FileHash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static Snapshot Read(string testAssembly, IReadOnlyList<string> paths, CancellationToken token, string? root = null)
    {
        var folder = Path.GetDirectoryName(testAssembly)!;
        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(folder);
        foreach (var path in paths)
            resolver.AddSearchDirectory(Path.GetDirectoryName(path)!);

        var modules = new List<ModuleDefinition>();
        try
        {
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                modules.Add(ModuleDefinition.ReadModule(path, new ReaderParameters { AssemblyResolver = resolver, InMemory = true }));
            }

            var scope = modules.ToDictionary(module => module.Assembly.Name.Name, StringComparer.OrdinalIgnoreCase);
            var testModule = modules[paths.ToList().FindIndex(path => RepoPath.Comparer.Equals(path, testAssembly))];
            var types = modules.SelectMany(module => AllTypes(module.Types)).ToArray();
            var methods = types.SelectMany(type => type.Methods).ToArray();
            var bodies = new Dictionary<string, string>(StringComparer.Ordinal);
            var shapes = new Dictionary<string, string>(StringComparer.Ordinal);
            var reverse = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var tests = new Dictionary<string, Test>(StringComparer.Ordinal);
            var uncertain = new HashSet<string>(StringComparer.Ordinal);
            var resourceReaders = new HashSet<string>(StringComparer.Ordinal);

            void Edge(string dependency, string consumer)
            {
                if (dependency == consumer) return;
                if (!reverse.TryGetValue(dependency, out var callers))
                    reverse.Add(dependency, callers = new(StringComparer.Ordinal));
                callers.Add(consumer);
            }

            // Virtual dispatch is deliberately over-approximated across possible implementations,
            // including calls through external interfaces. Explicit implementations use their slots too.
            static string Slot(string name, int arity) => "virtual!" + name + "/" + arity;
            foreach (var method in methods)
            {
                token.ThrowIfCancellationRequested();
                var key = DefinitionKey(method);
                if (method.IsVirtual)
                {
                    Edge(key, Slot(method.Name, method.Parameters.Count));
                    foreach (var implementation in method.Overrides)
                        Edge(key, Slot(implementation.Name, implementation.Parameters.Count));
                }

                bodies.Add(key, BodyHash(method));
                if (!method.HasBody)
                {
                    if (method.IsPInvokeImpl) uncertain.Add(key);
                    continue;
                }

                foreach (var instruction in method.Body.Instructions)
                {
                    switch (instruction.Operand)
                    {
                        case MethodReference reference:
                        {
                            var open = reference is GenericInstanceMethod generic ? generic.ElementMethod : reference;
                            var declaring = open.DeclaringType.GetElementType();
                            if (declaring.Scope is AssemblyNameReference assembly && scope.ContainsKey(assembly.Name)
                                || declaring.Scope is ModuleDefinition module && scope.ContainsKey(module.Assembly.Name.Name))
                            {
                                var target = open.Resolve() ?? throw new InvalidDataException("An in-scope call could not be resolved: " + reference.FullName);
                                Edge(DefinitionKey(target), key);
                            }

                            if (instruction.OpCode.Code is Code.Callvirt or Code.Ldvirtftn)
                                Edge(Slot(open.Name, open.Parameters.Count), key);

                            if (ResourceBoundary(declaring.FullName))
                                resourceReaders.Add(key);
                            if (DynamicBoundary(declaring.FullName, open.Name))
                                uncertain.Add(key);
                            break;
                        }
                        case FieldReference field:
                        {
                            var declaring = field.DeclaringType.GetElementType();
                            if (declaring.Scope is AssemblyNameReference assembly && scope.ContainsKey(assembly.Name)
                                || declaring.Scope is ModuleDefinition module && scope.ContainsKey(module.Assembly.Name.Name))
                            {
                                var definition = field.Resolve() ?? throw new InvalidDataException("An in-scope field could not be resolved: " + field.FullName);
                                // A static initializer can run before a field read, even with no explicit call.
                                foreach (var initializer in definition.DeclaringType.Methods.Where(m => m.IsConstructor && m.IsStatic))
                                    Edge(DefinitionKey(initializer), key);
                            }
                            break;
                        }
                        case CallSite:
                            uncertain.Add(key);
                            break;
                    }
                }

                foreach (var attribute in method.CustomAttributes)
                {
                    // MoveNext is invoked by the runtime rather than by an ordinary IL call.
                    if (attribute.AttributeType.FullName is
                        "System.Runtime.CompilerServices.AsyncStateMachineAttribute" or
                        "System.Runtime.CompilerServices.IteratorStateMachineAttribute" or
                        "System.Runtime.CompilerServices.AsyncIteratorStateMachineAttribute")
                    {
                        if (attribute.ConstructorArguments.Count != 1 ||
                            attribute.ConstructorArguments[0].Value is not TypeReference state ||
                            state.Resolve() is not { } stateType)
                            throw new InvalidDataException("Unresolved state machine: " + method.FullName);
                        foreach (var member in stateType.Methods)
                            Edge(DefinitionKey(member), key);
                    }
                }
            }

            foreach (var type in types)
            {
                // Scope structural changes out of the initial POC rather than pretending every
                // metadata change can be traced to a body. Include compiler-generated types.
                shapes.Add(TypeKey(type), ShapeHash(type));
                foreach (var initializer in type.Methods.Where(m => m.IsConstructor && m.IsStatic))
                    foreach (var member in type.Methods.Where(m => m != initializer))
                        Edge(DefinitionKey(initializer), DefinitionKey(member));

                if (type.Module != testModule || type.IsAbstract) continue;

                foreach (var method in type.Methods)
                {
                    var kind = TestKind(method);
                    if (kind == 0) continue;
                    if (type.HasGenericParameters || method.HasGenericParameters)
                        throw new InvalidDataException("Generic test identities are not supported by the experimental filter.");

                    var name = type.FullName.Replace('/', '+') + "." + method.Name;
                    var test = new Test(name, DefinitionKey(method), kind == 2);
                    if (!tests.TryAdd(name, test))
                        throw new InvalidDataException("Ambiguous test method identity: " + name);

                    foreach (var ancestor in Hierarchy(type, scope))
                    {
                        foreach (var lifecycle in ancestor.Methods.Where(m =>
                            m.IsConstructor || m.Name is "Dispose" or "DisposeAsync" or "InitializeAsync"))
                            Edge(DefinitionKey(lifecycle), test.Key);

                        foreach (var implementation in ancestor.Interfaces)
                        {
                            if (implementation.InterfaceType is GenericInstanceType fixture &&
                                (fixture.ElementType.FullName == "Xunit.IClassFixture" + (char)96 + "1" || fixture.ElementType.FullName == "Xunit.ICollectionFixture" + (char)96 + "1"))
                            {
                                var fixtureType = fixture.GenericArguments.Single().Resolve()
                                    ?? throw new InvalidDataException("Unresolved xUnit fixture.");
                                foreach (var member in fixtureType.Methods)
                                    Edge(DefinitionKey(member), test.Key);
                            }
                        }
                    }

                    // Data sources and custom test discovery may call code through reflection.
                    // Until providers are fully modeled, keep their consuming tests.
                    if (method.CustomAttributes.Any(a => a.AttributeType.FullName != "Xunit.FactAttribute" &&
                        a.AttributeType.FullName != "Xunit.TheoryAttribute" &&
                        a.AttributeType.FullName != "Xunit.InlineDataAttribute"))
                        uncertain.Add(test.Key);
                }
            }

            if (tests.Count == 0)
                throw new InvalidDataException("No xUnit test methods were found.");

            // xUnit collection/assembly fixture definitions have runner-only edges.
            // Initial implementation widens all tests when those constructs are present.
            if (types.Any(type => type.CustomAttributes.Any(a => a.AttributeType.FullName == "Xunit.CollectionDefinitionAttribute")) ||
                testModule.Assembly.CustomAttributes.Any(a => a.AttributeType.FullName == "Xunit.AssemblyFixtureAttribute"))
                uncertain.UnionWith(tests.Values.Select(test => test.Key));

            foreach (var module in modules)
            {
                shapes.Add("assembly!" + module.Assembly.Name.Name, Hash(
                    module.Assembly.Name.FullName + "\n" +
                    string.Join("\n", module.AssemblyReferences.Select(a => a.FullName).Order(StringComparer.Ordinal)) + "\n" +
                    Attributes(module.Assembly.CustomAttributes) + "\n" + Attributes(module.CustomAttributes)));
                foreach (var resource in module.Resources)
                {
                    if (resource is not EmbeddedResource embedded)
                        throw new InvalidDataException("Linked manifest resource is not supported.");
                    shapes.Add("resource!" + module.Assembly.Name.Name + "!" + resource.Name,
                        Convert.ToHexString(SHA256.HashData(embedded.GetResourceData())));
                }
            }

            // Files are keyed by relative path, not basename. External dependencies and copied
            // behavioral resources must agree between baseline and current build.
            var projectFiles = paths.Select(path => Path.GetFileName(path)).ToHashSet(RepoPath.Comparer);
            var other = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                token.ThrowIfCancellationRequested();
                var relative = RepoPath.FromFull(folder, path)!;
                if (!relative.Contains('/') && projectFiles.Contains(relative)) continue;
                if (Path.GetExtension(path).Equals(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
                // Microsoft.CodeCoverage.targets writes a deterministic source-root map containing
                // absolute checkout paths. This is coverage-only metadata, not a runtime input of
                // our ordinary VSTest invocation. Ignore only the exact generated file for this assembly.
                if (OutputContent.IsCoverageMap(relative, Path.GetFileNameWithoutExtension(testAssembly))) continue;
                other.Add(relative, root is null ? FileHash(path) : OutputContent.Hash(path, relative, root, projectFiles));
            }

            return new Snapshot(bodies, shapes, reverse, tests, uncertain, other) { ResourceReaders = resourceReaders };
        }
        finally
        {
            foreach (var module in modules) module.Dispose();
        }
    }

    internal static string? Incompatibility(Snapshot baseline, Snapshot current)
    {
        static string? Difference(Dictionary<string, string> a, Dictionary<string, string> b) =>
            a.Keys.Concat(b.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .FirstOrDefault(key => !a.TryGetValue(key, out var x) || !b.TryGetValue(key, out var y) || x != y);
        if (Difference(baseline.Shapes, current.Shapes) is { } shape)
            return "Structural metadata differs: " + shape;
        if (Difference(baseline.OtherFiles, current.OtherFiles) is { } file)
            return "Output dependency differs: " + file;
        if (!baseline.Bodies.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(current.Bodies.Keys))
            return "Method inventory differs.";
        if (!baseline.Tests.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(current.Tests.Keys))
            return "Test method inventory differs.";
        return null;
    }

    internal static Selection? Compare(Snapshot baseline, Snapshot current, bool resourceChange = false)
    {
        if (Incompatibility(baseline, current) is not null) return null;

        var changed = current.Bodies.Where(pair => baseline.Bodies[pair.Key] != pair.Value).Select(pair => pair.Key).ToArray();
        if (changed.Length == 0 && !resourceChange) return null; // source-reading tests and unmodeled inputs can observe the edit

        var selected = new HashSet<string>(StringComparer.Ordinal);
        void Walk(Snapshot snapshot)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<string>(changed.Concat(snapshot.Uncertain).Concat(resourceChange ? snapshot.ResourceReaders : []));
            while (queue.TryDequeue(out var node))
            {
                if (!seen.Add(node)) continue;
                if (snapshot.Reverse.TryGetValue(node, out var callers))
                    foreach (var caller in callers) queue.Enqueue(caller);
            }
            foreach (var test in snapshot.Tests.Values)
                if (seen.Contains(test.Key)) selected.Add(test.Name);
        }
        Walk(baseline);
        Walk(current);

        if (resourceChange && baseline.ResourceReaders.Count == 0 && current.ResourceReaders.Count == 0) return null;

        return new Selection(current.Tests.Values.Where(test => selected.Contains(test.Name))
            .OrderBy(test => test.Name, StringComparer.Ordinal).ToArray(), changed.Length, current.Uncertain.Count);
    }

    private static bool ResourceBoundary(string type) =>
        type.StartsWith("System.IO.", StringComparison.Ordinal) ||
        type.StartsWith("System.Resources.", StringComparison.Ordinal) ||
        type.StartsWith("Microsoft.Extensions.FileProviders.", StringComparison.Ordinal) ||
        type.StartsWith("Microsoft.Extensions.Configuration.", StringComparison.Ordinal) ||
        type.StartsWith("Jint.", StringComparison.Ordinal) ||
        type.StartsWith("System.Diagnostics.Process", StringComparison.Ordinal) ||
        type == "System.Reflection.Assembly";

    private static bool DynamicBoundary(string type, string method) =>
        ResourceBoundary(type) ||
        type.StartsWith("System.Reflection.", StringComparison.Ordinal) ||
        type == "System.Activator" || type == "System.Delegate" && method == "DynamicInvoke" ||
        type == "System.Type" && (method.StartsWith("Get", StringComparison.Ordinal) || method == "InvokeMember") ||
        type.StartsWith("System.IO.File", StringComparison.Ordinal) ||
        type.StartsWith("System.IO.Directory", StringComparison.Ordinal) ||
        type.StartsWith("System.IO.StreamReader", StringComparison.Ordinal) ||
        type.StartsWith("System.Diagnostics.Process", StringComparison.Ordinal) ||
        type.StartsWith("System.Text.Json.JsonSerializer", StringComparison.Ordinal) ||
        type.StartsWith("System.Xml.Serialization.", StringComparison.Ordinal) ||
        type.StartsWith("System.Runtime.CompilerServices.CallSite", StringComparison.Ordinal) ||
        type.StartsWith("Microsoft.Extensions.DependencyInjection.", StringComparison.Ordinal) ||
        type == "System.IServiceProvider" ||
        type.StartsWith("System.ComponentModel.TypeDescriptor", StringComparison.Ordinal) ||
        type.StartsWith("System.Runtime.InteropServices.", StringComparison.Ordinal) ||
        type.StartsWith("Newtonsoft.Json.", StringComparison.Ordinal) ||
        type.StartsWith("System.Linq.Expressions.", StringComparison.Ordinal) && method == "Compile";

    private static int TestKind(MethodDefinition method)
    {
        foreach (var attribute in method.CustomAttributes)
        {
            var name = attribute.AttributeType.FullName;
            if (name == "Xunit.TheoryAttribute") return 2;
            if (name == "Xunit.FactAttribute") return 1;
            if (name.StartsWith("System.", StringComparison.Ordinal)) continue;
            // Custom attributes may derive from Fact. Resolve, or let runner discovery
            // detect any mismatch and retain the entire project.
            try
            {
                var current = attribute.AttributeType.Resolve()?.BaseType;
                for (var depth = 0; current is not null && depth < 32; depth++)
                {
                    if (current.FullName == "Xunit.TheoryAttribute") return 2;
                    if (current.FullName == "Xunit.FactAttribute") return 1;
                    if (current.FullName == "System.Attribute") break;
                    current = current.Resolve()?.BaseType;
                }
            }
            catch (AssemblyResolutionException) { }
        }
        return 0;
    }

    private static IEnumerable<TypeDefinition> Hierarchy(TypeDefinition type, Dictionary<string, ModuleDefinition> scope)
    {
        for (TypeDefinition? current = type; current is not null;)
        {
            yield return current;
            var parent = current.BaseType?.GetElementType();
            if (parent is null || parent.FullName == "System.Object") yield break;
            if (parent.Scope is AssemblyNameReference assembly && !scope.ContainsKey(assembly.Name))
                throw new InvalidDataException("External test base class is not supported.");
            current = parent.Resolve() ?? throw new InvalidDataException("Unresolved test base class.");
        }
    }

    private static IEnumerable<TypeDefinition> AllTypes(IEnumerable<TypeDefinition> roots)
    {
        foreach (var type in roots)
        {
            yield return type;
            foreach (var child in AllTypes(type.NestedTypes)) yield return child;
        }
    }

    // Stable, symbolic operands rather than raw metadata tokens (the TestTrace approach).
    // Keep generated names and literal strings intact; ordinal shifts may over-select.
    internal static string BodyHash(MethodDefinition method, Func<string, string>? literalTransform = null,
        Func<string, string>? symbolTransform = null)
    {
        if (!method.HasBody) return "";
        var body = method.Body;
        var positions = body.Instructions.Select((instruction, index) => (instruction, index))
            .ToDictionary(pair => pair.instruction, pair => pair.index);
        int Position(Instruction? instruction) => instruction is null ? -1 : positions[instruction];
        string Symbol(string value) => symbolTransform is null ? value : symbolTransform(value);
        string Operand(object? operand) => operand switch
        {
            null => "",
            Instruction instruction => "branch:" + Position(instruction),
            Instruction[] targets => "switch:" + string.Join(",", targets.Select(Position)),
            MethodReference member => "method:" + Symbol(Key(member)),
            FieldReference member => "field:" + Symbol(member.DeclaringType.Scope?.Name + "!" + member.FullName),
            TypeReference type => "type:" + Symbol(type.Scope?.Name + "!" + type.FullName),
            ParameterDefinition parameter => "parameter:" + parameter.Index,
            VariableDefinition variable => "local:" + variable.Index,
            string literal => "string:" + Convert.ToHexString(Encoding.UTF8.GetBytes(literalTransform is null ? literal : literalTransform(literal))),
            float number => "float:" + BitConverter.SingleToInt32Bits(number),
            double number => "double:" + BitConverter.DoubleToInt64Bits(number),
            IFormattable number => number.ToString(null, System.Globalization.CultureInfo.InvariantCulture) ?? "",
            CallSite site => Symbol(site.FullName),
            _ => throw new InvalidDataException("Unsupported IL operand: " + operand.GetType().Name),
        };
        var text = new StringBuilder().Append(body.InitLocals).Append('\n');
        foreach (var variable in body.Variables) text.Append(Operand(variable.VariableType)).Append('\n');
        foreach (var instruction in body.Instructions)
            text.Append(instruction.OpCode.Name).Append(' ').Append(Operand(instruction.Operand)).Append('\n');
        foreach (var handler in body.ExceptionHandlers)
            text.Append(handler.HandlerType).Append('|').Append(Operand(handler.CatchType))
                .Append('|').Append(Position(handler.TryStart)).Append('|').Append(Position(handler.TryEnd))
                .Append('|').Append(Position(handler.HandlerStart)).Append('|').Append(Position(handler.HandlerEnd))
                .Append('|').Append(Position(handler.FilterStart)).Append('\n');
        return Hash(text.ToString());
    }

    private static string Attributes(IEnumerable<CustomAttribute> attributes, Func<string, string>? symbol = null,
        Func<byte[], byte[]>? blob = null) =>
        string.Join("\n", attributes.Select(attribute => (symbol?.Invoke(attribute.AttributeType.FullName) ?? attribute.AttributeType.FullName) + "|" +
            Convert.ToHexString(blob is not null && IsCompilerTypeAttribute(attribute)
                ? blob(attribute.GetBlob()) : attribute.GetBlob())).Order(StringComparer.Ordinal));

    // Only normalize type identities inside known compiler attributes whose
    // payload is a type reference, not arbitrary user attribute string values.
    private static bool IsCompilerTypeAttribute(CustomAttribute attribute) =>
        attribute.AttributeType.FullName is "System.Runtime.CompilerServices.AsyncStateMachineAttribute" or
            "System.Runtime.CompilerServices.IteratorStateMachineAttribute" or
            "System.Runtime.CompilerServices.AsyncIteratorStateMachineAttribute";

    internal static string ShapeHash(TypeDefinition type, Func<string, string>? symbolTransform = null,
        Func<byte[], byte[]>? blobTransform = null)
    {
        string Symbol(string? value) => value is null ? "" : symbolTransform?.Invoke(value) ?? value;
        string Attr(IEnumerable<CustomAttribute> values) => Attributes(values, symbolTransform, blobTransform);
        var text = new StringBuilder().Append(Symbol(type.FullName)).Append('|').Append(type.Attributes)
            .Append('|').Append(Symbol(type.BaseType?.FullName)).Append('|').Append(type.PackingSize).Append('|').Append(type.ClassSize)
            .Append('\n').Append(Attr(type.CustomAttributes));
        foreach (var parameter in type.GenericParameters)
            AppendGeneric(text, parameter, symbolTransform, blobTransform);
        foreach (var implementation in type.Interfaces)
            text.Append('\n').Append(Symbol(implementation.InterfaceType.FullName));
        foreach (var field in type.Fields)
            text.Append('\n').Append(Symbol(field.FullName)).Append('|').Append(field.Attributes).Append('|').Append(field.Offset)
                .Append('|').Append(field.HasConstant ? field.Constant : "").Append('|')
                .Append(Convert.ToHexString(field.InitialValue ?? [])).Append('|').Append(Attr(field.CustomAttributes));
        foreach (var property in type.Properties)
            text.Append('\n').Append(Symbol(property.FullName)).Append('|').Append(property.Attributes).Append('|').Append(Attr(property.CustomAttributes));
        foreach (var evt in type.Events)
            text.Append('\n').Append(Symbol(evt.FullName)).Append('|').Append(evt.Attributes).Append('|').Append(Attr(evt.CustomAttributes));
        foreach (var method in type.Methods)
        {
            text.Append('\n').Append(Symbol(method.FullName)).Append('|').Append(method.Attributes).Append('|').Append(method.ImplAttributes)
                .Append('|').Append(Attr(method.CustomAttributes)).Append('|').Append(Attr(method.MethodReturnType.CustomAttributes));
            foreach (var parameter in method.Parameters)
                text.Append('|').Append(parameter.Name).Append('|').Append(parameter.Attributes).Append('|')
                    .Append(parameter.HasConstant ? parameter.Constant : "").Append('|').Append(Attr(parameter.CustomAttributes));
            foreach (var parameter in method.GenericParameters) AppendGeneric(text, parameter);
            foreach (var implementation in method.Overrides) text.Append('|').Append(Symbol(Key(implementation)));
        }
        return Hash(text.ToString());
    }

    private static void AppendGeneric(StringBuilder text, GenericParameter parameter, Func<string, string>? symbol = null,
        Func<byte[], byte[]>? blob = null)
    {
        text.Append('|').Append(parameter.Name).Append('|').Append(parameter.Attributes).Append('|').Append(Attributes(parameter.CustomAttributes, symbol, blob));
        foreach (var constraint in parameter.Constraints) text.Append('|').Append(symbol?.Invoke(constraint.ConstraintType.FullName) ?? constraint.ConstraintType.FullName);
    }
}
