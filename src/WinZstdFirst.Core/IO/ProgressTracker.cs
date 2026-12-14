using System.Diagnostics;

namespace WinZstdFirst.Core.IO;

/// <summary>진행률을 누적하고 UI가 감당할 수 있는 빈도(기본 50ms)로만 보고한다.</summary>
internal sealed class ProgressTracker(IProgress<ArchiveProgress>? progress, long totalBytes)
{
    private const long IntervalMs = 50;
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private long _lastReport = -IntervalMs;

    public long Processed { get; private set; }
    public long Total { get; set; } = totalBytes;
    public int ItemsDone { get; set; }
    public string? CurrentItem { get; set; }

    public void Add(int bytes)
    {
        Processed += bytes;
        Report(force: false);
    }

    public void Report(bool force)
    {
        if (progress is null) return;
        long now = _sw.ElapsedMilliseconds;
        if (!force && now - _lastReport < IntervalMs) return;
        _lastReport = now;
        progress.Report(new ArchiveProgress(Processed, Total, CurrentItem, ItemsDone));
    }
}
