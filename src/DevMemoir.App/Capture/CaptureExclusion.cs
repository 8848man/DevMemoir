using DevMemoir.App.Data;

namespace DevMemoir.App.Capture;

internal static class CaptureExclusion
{
    public static bool Matches(WindowInfo window, AppSettings settings) =>
        (settings.ExcludedProcesses ?? []).Contains(window.ProcessName, StringComparer.OrdinalIgnoreCase)
        || (settings.ExcludedWindowTitles ?? []).Any(rule =>
            !string.IsNullOrWhiteSpace(rule) && window.Title.Contains(rule, StringComparison.OrdinalIgnoreCase));

    public static bool CanSave(WindowInfo original, WindowInfo? current, AppSettings settings) =>
        current is not null && original.Handle == current.Handle
        && !Matches(original, settings) && !Matches(current, settings);
}
