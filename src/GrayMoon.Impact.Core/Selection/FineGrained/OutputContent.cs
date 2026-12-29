using System.Security.Cryptography;
using System.Text.Json;

namespace GrayMoon.Impact.Core.Selection.FineGrained;

/// <summary>Only explicitly understood build metadata is normalized. Actual runtime
/// resources remain content-hashed, including XML and arbitrary JSON.</summary>
internal static class OutputContent
{
    internal static bool IsCoverageMap(string relative, string assemblyName) =>
        relative == ".msCoverageSourceRootsMapping_" + assemblyName ||
        relative == "CoverletSourceRootsMapping_" + assemblyName;

    internal static string Hash(string path, string relative, string root, IReadOnlySet<string> assemblyNames)
    {
        const string suffix = ".staticwebassets.runtime.json";
        if (relative.Contains('/') || !relative.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ||
            !assemblyNames.Contains(relative[..^suffix.Length] + ".dll"))
            return AssemblyImpact.FileHash(path);

        // ASP.NET runtime manifests contain absolute content roots. Compare their
        // location within the corresponding checkout, preserving external locations
        // and every other JSON property, including the entire asset tree.
        using var source = File.OpenRead(path);
        using var document = JsonDocument.Parse(source);
        if (!document.RootElement.TryGetProperty("ContentRoots", out var roots) ||
            roots.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Unknown static web assets manifest format: " + relative);

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var property in document.RootElement.EnumerateObject())
            {
                writer.WritePropertyName(property.Name);
                if (property.Name != "ContentRoots")
                {
                    property.Value.WriteTo(writer);
                    continue;
                }

                writer.WriteStartArray();
                foreach (var value in roots.EnumerateArray())
                {
                    var location = value.GetString() ?? throw new InvalidDataException("Invalid static web asset root.");
                    if (Path.IsPathFullyQualified(location) && RepoPath.FromFull(root, location) is { } local)
                    {
                        // Distinguish normalized local paths from arbitrary external strings.
                        writer.WriteStartObject();
                        writer.WriteString("checkoutRelative", local.TrimEnd('/'));
                        writer.WriteEndObject();
                    }
                    else writer.WriteStringValue(location);
                }
                writer.WriteEndArray();
            }
            writer.WriteEndObject();
        }
        return Convert.ToHexString(SHA256.HashData(buffer.ToArray()));
    }
}
