using GrayMoon.Impact.Core.Running;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Names are method-level selection keys, not case or result-row IDs.</summary>
internal static class TestIdentity
{
    internal static string Normalize(string name)
    {
        // xUnit may append parameters to the FQN, including dots in values.
        // Reconstruct the complete FQN before removing its argument suffix.
        var parameters = name.IndexOf('(');
        return (parameters < 0 ? name : name[..parameters]).Trim();
    }

    internal static string? Method(TestResult result) =>
        result.ClassName is null || result.MethodName is null
            ? null : Normalize(result.ClassName + "." + result.MethodName);

    internal static string MethodName(string name) => name[(name.LastIndexOf('.') + 1)..];
}

internal sealed record RecordedCase(string Name, int Starts);
internal sealed record ReconciledTests(Dictionary<string, int> Methods,
    Dictionary<string, string> ScopeMethods, HashSet<string> Uncertain, HashSet<string> Theories);

/// <summary>Join VSTest cases to TRX rows, then validate against actual woven method entries.</summary>
internal static class TestIdentityReconciler
{
    internal static ReconciledTests Reconcile(IReadOnlyDictionary<string, RecordedCase> cases,
        IReadOnlyDictionary<string, Dictionary<int, int>> entries, IReadOnlyList<TestResult> results,
        IReadOnlyList<RecordingWeaver.Site> sites)
    {
        var known = sites.Select((site, id) => (site, id)).Where(x => x.site.Test is not null)
            .ToDictionary(x => x.id, x => x.site.Test!);
        var names = known.Values.ToHashSet(StringComparer.Ordinal);
        var methods = new Dictionary<string, int>(StringComparer.Ordinal);
        var scopeMethods = new Dictionary<string, string>(StringComparer.Ordinal);
        var uncertain = new HashSet<string>(StringComparer.Ordinal);
        var theories = new HashSet<string>(StringComparer.Ordinal);

        if (results.Count == 0 || results.Any(r => r.CaseId is null || r.CaseId == Guid.Empty ||
            TestIdentity.Method(r) is not { } method || !IndexStore.ValidName(method)))
            throw new InvalidDataException("TRX contains a result without a supported test identity.");

        var byId = results.GroupBy(r => r.CaseId!.Value.ToString("D"), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);

        foreach (var (key, rows) in byId)
        {
            var rowNames = rows.Select(r => TestIdentity.Method(r)!).Distinct(StringComparer.Ordinal).ToArray();
            if (rowNames.Length != 1)
                throw new InvalidDataException($"TRX case {key} has conflicting method identities: {string.Join(", ", rowNames.Take(3))}");
            var method = rowNames[0];
            methods[method] = methods.GetValueOrDefault(method) + rows.Length;
            var passed = rows.Count(r => r.Status == TestResultStatus.Passed);
            if (rows.Any(r => r.Status == TestResultStatus.Skipped)) uncertain.Add(method);

            if (!cases.TryGetValue(key, out var recorded))
            {
                if (passed == 0) continue;
                throw new InvalidDataException($"TRX case {key} ({method}) has {passed} passed rows but no matching collector case.");
            }
            if (TestIdentity.Normalize(recorded.Name) != method)
                throw new InvalidDataException($"Case {key} names disagree: collector '{recorded.Name}', TRX '{method}'.");
            if (recorded.Starts <= 0 || recorded.Starts > rows.Length)
                throw new InvalidDataException($"Case {key} ({method}) has {recorded.Starts} starts for {rows.Length} TRX rows.");

            var observed = entries.GetValueOrDefault(key) ?? new Dictionary<int, int>();
            // One case can represent many deferred theory rows; method-entry counts,
            // unlike the number of VSTest start events, measure actual invocations.
            if (observed.Any(e => e.Value <= 0 || !known.ContainsKey(e.Key)))
                throw new InvalidDataException($"Case {key} ({method}) contains an invalid test-entry probe.");
            var observedNames = observed.Keys.Select(id => known[id]).Distinct(StringComparer.Ordinal).ToArray();
            if (passed > 0 && (observedNames.Length != 1 ||
                observedNames[0] != method && (names.Contains(method) ||
                    TestIdentity.MethodName(observedNames[0]) != TestIdentity.MethodName(method)) ||
                observed.Values.Sum() < passed || observed.Values.Sum() > rows.Length))
                throw new InvalidDataException($"Case {key} ({method}) has {passed} passed / {rows.Length} total rows, but {observed.Values.Sum()} woven entries ({string.Join(", ", observedNames.Take(3))}).");

            // Inherited methods may be reported with the concrete test class rather
            // than their declaring class. A matching GUID and unique woven method
            // entry are required. No display-name or substring guess is allowed.
            if (observedNames.Length == 1 && observedNames[0] != method) uncertain.Add(method);
            scopeMethods.Add(key, method);
            if (rows.Length > 1 || recorded.Name.Contains('(') ||
                observed.Keys.Any(id => sites[id].IsTheory))
                theories.Add(method);
        }

        if (cases.Keys.Any(key => !byId.ContainsKey(key)))
            throw new InvalidDataException("Collector case without TRX rows: " +
                string.Join(", ", cases.Where(c => !byId.ContainsKey(c.Key)).Take(3).Select(c => c.Key + " " + c.Value.Name)));
        if (entries.Keys.Any(key => !scopeMethods.ContainsKey(key)))
            throw new InvalidDataException("Woven test entry outside a reconciled case: " +
                string.Join(", ", entries.Keys.Where(key => !scopeMethods.ContainsKey(key)).Take(3)));

        return new ReconciledTests(methods, scopeMethods, uncertain, theories);
    }
}
