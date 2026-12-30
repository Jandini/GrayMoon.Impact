using System.Diagnostics;
using System.Globalization;

namespace GrayMoon.Impact.Recorder;

/// <summary>Optional, throttled telemetry. Never participates in dependency
/// evidence or test success. Writes at most once a second plus session bounds.</summary>
internal sealed class RecordingProgressWriter(string path)
{
    private readonly object _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _lastWrite = -1000;
    private int _started;
    private int _completed;

    internal void StartSession() { lock (_gate) Write(force: true); }
    internal void StartCase() { lock (_gate) { _started++; Write(force: false); } }
    internal void EndCase() { lock (_gate) { _completed++; Write(force: false); } }
    internal void EndSession() { lock (_gate) Write(force: true); }

    private void Write(bool force)
    {
        var now = _clock.ElapsedMilliseconds;
        if (!force && now - _lastWrite < 1000) return;
        _lastWrite = now;
        try
        {
            File.WriteAllText(path + ".tmp",
                _started.ToString(CultureInfo.InvariantCulture) + "\t" +
                _completed.ToString(CultureInfo.InvariantCulture));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Progress is best effort and must never fail a test session.
        }
    }
}
