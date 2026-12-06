namespace EduCore.Api;

/// <summary>
/// Peak deferral (Peak:Enabled). Exam close times are known in advance: while ExamWindowMonitor counts at least
/// Peak:MinOpenAttempts open attempts on exams closing within the lead window, the outbox publisher and the grading worker
/// pause so PostgreSQL CPU goes to the submit path. The deferral window is the last Peak:LeadSeconds (default 180)
/// before an exam closes, when the end-of-exam rush happens; admission pre-scaling keeps its longer window. Receipts and outbox rows are committed before the 202, so pausing
/// only delays grading; it cannot lose a submission. When the window ends (attempts submitted or closed) both resume
/// and catch up. Peak:MaxPauseSeconds caps one pause so a stuck window cannot stop grading indefinitely.
/// </summary>
public sealed class PeakGate(IConfiguration config, ILogger<PeakGate> logger)
{
    private readonly bool _enabled = config.GetValue("Peak:Enabled", false);
    private readonly int _minOpen = Math.Max(1, config.GetValue("Peak:MinOpenAttempts", 500));
    private readonly TimeSpan _maxPause = TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Peak:MaxPauseSeconds", 300), 5, 3600));

    public TimeSpan Lead { get; } = TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Peak:LeadSeconds", 180), 10, 3600));
    private volatile bool _active;
    private long _activeSinceTicks;

    public bool Enabled => _enabled;

    /// <summary>Called by ExamWindowMonitor after each refresh with the total across tenants.</summary>
    public void Update(int openAttemptsClosingSoon)
    {
        var active = _enabled && openAttemptsClosingSoon >= _minOpen;
        if (active == _active) return;
        if (active) Interlocked.Exchange(ref _activeSinceTicks, DateTimeOffset.UtcNow.UtcTicks);
        _active = active;
        logger.LogInformation("PEAK_DEFER {State} openAttemptsInLeadWindow={Open} threshold={Threshold}", active ? "on" : "off", openAttemptsClosingSoon, _minOpen);
    }

    /// <summary>True while background DB work should wait.</summary>
    public bool ShouldDefer => _active && DateTimeOffset.UtcNow.UtcTicks - Interlocked.Read(ref _activeSinceTicks) < _maxPause.Ticks;

    public async Task WaitAsync(CancellationToken ct)
    {
        while (ShouldDefer) await Task.Delay(200, ct);
    }
}
