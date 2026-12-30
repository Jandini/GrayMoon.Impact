using System.Globalization;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Poll the recorder's optional atomic progress file without touching
/// the recording protocol. Partial or missing diagnostics never affect results.</summary>
internal static class RecordingProgressReader
{
    internal static (int Started, int Completed)? Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 128) return null;
            using var reader = new StreamReader(stream);
            var values = reader.ReadToEnd().TrimEnd().Split('\t');
            if (values.Length == 2 &&
                int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out var started) &&
                int.TryParse(values[1], NumberStyles.None, CultureInfo.InvariantCulture, out var completed) &&
                completed <= started)
                return (started, completed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // No snapshot yet, or temporarily inaccessible on Windows.
        }
        return null;
    }
}
