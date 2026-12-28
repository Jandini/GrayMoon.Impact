using System.Text.Json;

namespace GrayMoon.Impact.Core.Projects;

internal static class GlobalJson
{
    private const string MtpRunner = "Microsoft.Testing.Platform";

    private static readonly JsonDocumentOptions Options = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Reads the global.json that the SDK uses for a command in this folder: the nearest one in it or above it.</summary>
    public static bool SelectsMtp(string folder)
    {
        for (var current = new DirectoryInfo(folder); current is not null; current = current.Parent)
        {
            var path = Path.Combine(current.FullName, "global.json");
            if (!File.Exists(path))
                continue;

            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path), Options);
                return document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty("test", out var test)
                    && test.ValueKind == JsonValueKind.Object
                    && test.TryGetProperty("runner", out var runner)
                    && runner.ValueKind == JsonValueKind.String
                    && string.Equals(runner.GetString(), MtpRunner, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                throw new ImpactException(ImpactExitCode.Analysis, $"The file '{path}' cannot be read: {ex.Message}", ex);
            }
        }

        return false;
    }
}
