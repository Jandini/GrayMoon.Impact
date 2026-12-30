using System.Globalization;

namespace GrayMoon.Impact.Core.Indexing;

/// <summary>Human-readable elapsed durations for recording summaries.
/// Machine-readable execution reports retain their numeric millisecond fields.</summary>
internal static class RecordingDuration
{
    internal static string Format(long milliseconds)
    {
        // Round once before splitting units so 59.96 s is displayed as 1m 0.0s.
        var tenths = milliseconds / 100 + (milliseconds % 100 >= 50 ? 1 : 0);
        var hours = tenths / 36000;
        var minutes = tenths / 600 % 60;
        var seconds = tenths % 600 / 10.0;
        return hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}h {minutes}m {seconds:0.0}s")
            : minutes > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{minutes}m {seconds:0.0}s")
                : string.Create(CultureInfo.InvariantCulture, $"{seconds:0.0}s");
    }
}
