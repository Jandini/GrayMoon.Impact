using System.Globalization;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Poll the recorder's optional atomic progress file without touching
/// the recording protocol. Partial or missing diagnostics never affect results.</summary>
internal static class RecordingProgressReader
{
    internal static async Task<T> ObserveAsync<T>(Task<T> execution, string progressPath, IndexRecordingProgress state,
        Action<IndexRecordingProgress>? observe)
    {
        if (observe is not null)
        {
            (int Started, int Completed, string? CurrentTest)? last = null;
            void Update()
            {
                var snapshot = Read(progressPath);
                if (snapshot is not { } counts || snapshot == last) return;
                if (last is { } previous && (counts.Started < previous.Started || counts.Completed < previous.Completed)) return;
                last = counts;
                observe(state with { CasesStarted = counts.Started, CasesCompleted = counts.Completed, CurrentTest = counts.CurrentTest });
            }
            while (await Task.WhenAny(execution, Task.Delay(1000)).ConfigureAwait(false) != execution) Update();
            Update();
        }
        return await execution.ConfigureAwait(false);
    }

    internal static (int Started, int Completed, string? CurrentTest)? Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 8192) return null;
            using var reader = new StreamReader(stream);
            var values = reader.ReadToEnd().TrimEnd().Split('\t');
            if (values.Length is 2 or 3 &&
                int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out var started) &&
                int.TryParse(values[1], NumberStyles.None, CultureInfo.InvariantCulture, out var completed) &&
                completed <= started)
                return (started, completed, values.Length == 3 && values[2].Length != 0
                    ? System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(values[2])) : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            // No snapshot yet, or temporarily inaccessible on Windows.
        }
        return null;
    }
}
