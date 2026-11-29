using DevMemoir.App.Data;

namespace DevMemoir.App.Capture;

internal static class CaptureExclusionSelfTest
{
    public static void Run()
    {
        var settings = new AppSettings(true, true, false, 1, 2, ["private.exe"], ["Secret Project"]);
        var original = new WindowInfo((IntPtr)123, "editor", "Draft - Editor");
        var changed = original with { Title = "Final - Editor" };
        Check(CaptureExclusion.CanSave(original, changed, settings), "Changing a safe title must allow capture");
        Check(CaptureExclusion.Matches(changed with { Title = "my SECRET PROJECT notes" }, settings),
            "Title rules must match substrings without case sensitivity");
        Check(!CaptureExclusion.CanSave(original with { Title = "Secret Project - Draft" }, changed, settings),
            "An excluded original title must discard the frame");
        Check(!CaptureExclusion.CanSave(original, changed with { Title = "Secret Project - Final" }, settings),
            "An excluded current title must discard the frame");
        Check(!CaptureExclusion.CanSave(original, changed with { ProcessName = "PRIVATE.EXE" }, settings),
            "An excluded current process must discard the frame");
        Check(!CaptureExclusion.CanSave(original with { ProcessName = "private.exe" }, changed, settings),
            "An excluded original process must discard the frame");
        Check(!CaptureExclusion.CanSave(original, changed with { Handle = (IntPtr)456 }, settings),
            "A different foreground window must discard the frame");
        Check(!CaptureExclusion.CanSave(original, null, settings), "A missing foreground window must discard the frame");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
