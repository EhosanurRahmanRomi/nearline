using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace Nearline.Desktop;

public sealed class TransferRow(string name, string device, long bytes, bool incoming, Geometry icon) : INotifyPropertyChanged
{
    private string? _message;
    private long _transferred;
    private readonly Stopwatch _clock = new();
    private readonly Queue<(double Time, long Bytes)> _samples = new();
    private double _lastChange;
    private double _rate;
    private bool _stalled;
    private bool _preparing;

    public void PrepareFolder()
    {
        _preparing = true;
        Refresh();
    }

    public void SetFolderSize(long size)
    {
        bytes = size;
        _preparing = false;
        Refresh();
    }

    public string Name { get; } = name;
    public Geometry Icon { get; } = icon;
    public bool Finished { get; private set; }
    public bool Failed { get; private set; }
    public bool Preparing => _preparing && !Finished;
    public string ShortSpeed => Speed.Split("  ·  ")[0];
    public string Summary => Finished || Preparing ? Detail :
        $"{(incoming ? "From" : "To")} {device}  ·  {FormatSize(_transferred)} of {FormatSize(bytes)}";
    public double Percent => Finished && !Failed ? 100 : bytes == 0 ? 0 : Math.Min(100, 100.0 * _transferred / bytes);
    public Visibility ProgressVisibility => Finished ? Visibility.Collapsed : Visibility.Visible;
    public Brush StatusColor => Failed ? Brushes.Firebrick : Finished ? Brushes.SeaGreen : Brushes.DarkSlateGray;
    public string Status
    {
        get
        {
            if (Failed) return "Failed";
            if (Finished) return incoming ? "Received" : "Sent";
            if (_preparing) return "Preparing…";
            if (!_clock.IsRunning) return "Queued";
            if (_transferred >= bytes) return "Finishing…";
            if (_stalled) return "Waiting for data";
            if (_transferred == 0) return "Connecting…";
            return $"{(incoming ? "Receiving" : "Sending")}  {Math.Floor(Percent):0}%";
        }
    }
    public string Detail => $"{(incoming ? "From" : "To")} {device}" + (_preparing ? "" : $"  ·  {FormatSize(bytes)}") +
        (string.IsNullOrEmpty(_message) ? "" : $"  ·  {_message}");

    public string Speed
    {
        get
        {
            if (Failed || bytes == 0 || !_clock.IsRunning && !Finished) return "";
            if (_stalled) return "0 MB/s";
            if (_rate <= 0) return "Measuring…";
            var mb = _rate / 1_000_000;
            return $"{(Finished ? "Avg  " : "")}{mb:0.00} MB/s  ·  {mb * 8:0.0} Mb/s";
        }
    }

    public string TimeEstimate
    {
        get
        {
            if (Failed) return "";
            if (Finished) return $"Took {Duration(_clock.Elapsed.TotalSeconds)}";
            if (_rate <= 0 || _stalled || _transferred >= bytes) return "";
            return $"~{Duration((bytes - _transferred) / _rate)} left";
        }
    }

    public Visibility MetricsVisibility => Speed.Length > 0 || TimeEstimate.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Advance(long count)
    {
        if (Finished || count < _transferred) return;
        if (!_clock.IsRunning)
        {
            _clock.Start();
            _samples.Enqueue((0, 0));
        }
        if (count > _transferred) _lastChange = _clock.Elapsed.TotalSeconds;
        _transferred = count;
        Tick();
    }

    public void Tick()
    {
        if (!_clock.IsRunning) return;
        var now = _clock.Elapsed.TotalSeconds;
        _stalled = now - _lastChange > 4 && _transferred < bytes;
        while (_samples.Count > 1 && now - _samples.Peek().Time > 4) _samples.Dequeue();
        var oldest = _samples.Peek();
        if (now - oldest.Time >= 0.45)
            _rate = (_transferred - oldest.Bytes) / (now - oldest.Time);
        _samples.Enqueue((now, _transferred));
        Refresh();
    }

    public void Complete(bool success, string? message)
    {
        _clock.Stop();
        _samples.Clear();
        _stalled = false;
        _rate = _clock.Elapsed.TotalSeconds > 0 ? bytes / _clock.Elapsed.TotalSeconds : 0;
        Finished = true;
        Failed = !success;
        _message = message;
        Refresh();
    }

    private void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    private static string Duration(double seconds)
    {
        if (seconds < 1) return "<1s";
        if (seconds > 86400 * 999) return "over 999 days";
        var span = TimeSpan.FromSeconds(Math.Ceiling(seconds));
        if (span.Days > 0) return $"{span.Days}d {span.Hours}h";
        if (span.Hours > 0) return $"{span.Hours}h {span.Minutes}m";
        return span.Minutes > 0 ? $"{span.Minutes}m {span.Seconds:00}s" : $"{span.Seconds}s";
    }

    private static string FormatSize(long size)
    {
        var units = new[] { "B", "KiB", "MiB", "GiB", "TiB", "PiB" };
        double value = size;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:0.#} {units[unit]}";
    }
}
