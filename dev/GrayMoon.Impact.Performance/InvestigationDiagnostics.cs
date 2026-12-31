using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;

internal static class InvestigationDiagnostics
{
    internal sealed record ClassTiming(string ClassName, int Rows, double Seconds);

    internal static ClassTiming[] ClassDurations(string trx)
    {
        var xml = XDocument.Load(trx);
        XNamespace ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
        var classes = xml.Descendants(ns + "UnitTest").GroupBy(t => (string?)t.Attribute("id") ?? "")
            .ToDictionary(g => g.Key, g => (string?)g.First().Element(ns + "TestMethod")?.Attribute("className") ?? "");
        return xml.Descendants(ns + "UnitTestResult").Select(row =>
        {
            var cls = classes.GetValueOrDefault((string?)row.Attribute("testId") ?? "") ?? "";
            var duration = TimeSpan.TryParse((string?)row.Attribute("duration"), CultureInfo.InvariantCulture, out var d) ? d.TotalSeconds : 0;
            return (cls, duration);
        }).GroupBy(r => r.cls).Select(g => new ClassTiming(g.Key, g.Count(), g.Sum(x => x.duration))).ToArray();
    }

    internal static object GitTrace(string directory)
    {
        var commands = new Dictionary<string, (int Count, double Seconds, double Max)>(StringComparer.Ordinal);
        var regions = new Dictionary<string, (int Count, double Seconds)>(StringComparer.Ordinal);
        int files = 0, completed = 0, malformed = 0, missing = 0, discarded = 0;
        double seconds = 0;
        foreach (var file in Directory.EnumerateFiles(directory))
        {
            if (Path.GetFileName(file).Contains("discard", StringComparison.Ordinal)) { discarded++; continue; }
            files++;
            string command = "(unknown)";
            double? elapsed = null;
            foreach (var line in File.ReadLines(file))
            {
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var e = doc.RootElement;
                    if (!e.TryGetProperty("event", out var type)) continue;
                    switch (type.GetString())
                    {
                        case "cmd_name":
                            if (e.TryGetProperty("name", out var name)) command = name.GetString() ?? command;
                            break;
                        case "exit":
                        case "atexit":
                            if (e.TryGetProperty("t_abs", out var abs) && abs.TryGetDouble(out var duration))
                                elapsed = Math.Max(elapsed ?? 0, duration);
                            break;
                        case "region_leave":
                            if (e.TryGetProperty("category", out var cat) && e.TryGetProperty("label", out var label) &&
                                e.TryGetProperty("t_rel", out var relative) && relative.TryGetDouble(out var time))
                            {
                                var key = cat.GetString() + "/" + label.GetString();
                                var old = regions.GetValueOrDefault(key);
                                regions[key] = (old.Count + 1, old.Seconds + time);
                            }
                            break;
                    }
                }
                catch (JsonException) { malformed++; }
            }
            if (elapsed is not { } value) { missing++; continue; }
            completed++;
            seconds += value;
            var prior = commands.GetValueOrDefault(command);
            commands[command] = (prior.Count + 1, prior.Seconds + value, Math.Max(prior.Max, value));
        }
        return new
        {
            files, completed, missing, malformed, discarded, totalGitProcessSeconds = seconds,
            topCommands = commands.Select(p => new { command = p.Key, count = p.Value.Count, totalSeconds = p.Value.Seconds, maxSeconds = p.Value.Max })
                .OrderByDescending(x => x.totalSeconds).Take(30),
            topRegions = regions.Select(p => new { region = p.Key, count = p.Value.Count, totalSeconds = p.Value.Seconds })
                .OrderByDescending(x => x.totalSeconds).Take(30),
            note = "Trace2 internal process and nested region sums overlap and exclude some OS launch/wait costs; not wall-time attribution. Commands that suppress tracing are not counted.",
        };
    }
}
