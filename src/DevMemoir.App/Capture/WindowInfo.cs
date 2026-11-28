using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace DevMemoir.App.Capture;

internal sealed record WindowInfo(IntPtr Handle, string ProcessName, string Title);

internal static class ForegroundWindow
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    public static IntPtr Handle => GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    public static WindowInfo? Current()
    {
        var handle = GetForegroundWindow();
        if (handle == IntPtr.Zero || !IsWindowVisible(handle) || IsIconic(handle)) return null;
        GetWindowThreadProcessId(handle, out var id);
        if (id == 0) return null;
        try
        {
            using var process = Process.GetProcessById(checked((int)id));
            var title = new StringBuilder(512);
            GetWindowText(handle, title, title.Capacity);
            return new WindowInfo(handle, process.ProcessName, title.ToString());
        }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }
}
