namespace DevMemoir.App.Capture;

internal sealed class RepeatAlertTracker
{
    private long? _alertedGroup;
    private long? _currentGroup;
    private int _currentThreshold;
    private bool _suppressedForSession;
    public int CurrentThreshold => _currentThreshold;

    public bool ShouldNotify(long? groupId, int occurrenceCount, int threshold, bool enabled)
    {
        if (groupId != _currentGroup)
        {
            _currentGroup = groupId;
            _currentThreshold = threshold;
        }
        if (!enabled || _suppressedForSession || groupId is null || groupId == _alertedGroup
            || occurrenceCount != _currentThreshold) return false;
        _alertedGroup = groupId;
        return true;
    }

    public void Continue(bool suppressForSession)
    {
        if (suppressForSession) _suppressedForSession = true;
    }

    public void ResetRun()
    {
        _alertedGroup = null;
        _currentGroup = null;
    }

    public void ResetSession()
    {
        _alertedGroup = null;
        _currentGroup = null;
        _suppressedForSession = false;
    }
}
