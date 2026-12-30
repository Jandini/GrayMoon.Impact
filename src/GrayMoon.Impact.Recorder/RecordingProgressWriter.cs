using System.Globalization;

namespace GrayMoon.Impact.Recorder;

/// <summary>Optional periodic telemetry independent of test callback frequency.
/// Never participates in dependency evidence or test success.</summary>
internal sealed class RecordingProgressWriter(string path)
{
    private readonly object _gate = new();
    private Timer? _timer;
    private bool _ended;
    private int _started;
    private int _completed;
    private string _current = "";

    internal void StartSession()
    {
        lock (_gate)
        {
            Write();
            _timer = new Timer(_ => { lock (_gate) { if (!_ended) Write(); } },
                null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }
    }

    internal void StartCase(string name)
    {
        lock (_gate)
        {
            _started++;
            _current = name.Length <= 1024 ? name : name[..1024];
        }
    }

    internal void EndCase() { lock (_gate) { _completed++; _current = ""; } }

    internal void EndSession()
    {
        lock (_gate)
        {
            _ended = true;
            _timer?.Dispose();
            Write();
        }
    }

    private void Write()
    {
        try
        {
            File.WriteAllText(path + ".tmp",
                _started.ToString(CultureInfo.InvariantCulture) + "\t" +
                _completed.ToString(CultureInfo.InvariantCulture) + "\t" +
                Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(_current)));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Progress is best effort and must never fail a test session.
        }
    }
}
