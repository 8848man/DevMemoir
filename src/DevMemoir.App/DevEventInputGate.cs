using DevMemoir.App.Data;

namespace DevMemoir.App;

internal static class DevEventInputGate
{
    public static string? AcceptedSession(AppStore store, string? sessionId, bool stopping,
        ref bool pausedReported)
    {
        var settings = store.Settings;
        if (!stopping && sessionId is not null && settings.RecordingEnabled && !settings.Paused)
            return sessionId;

        if (settings.Paused && sessionId is not null && !pausedReported)
        {
            store.RecordGap(sessionId, "event_input_paused");
            pausedReported = true;
        }
        return null;
    }
}
