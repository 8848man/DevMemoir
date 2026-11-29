using System.Runtime.InteropServices;

namespace DevMemoir.App.Capture;

// Low-level hooks run on the thread that installs them. Keep its message pump
// independent of the WPF dispatcher, which can be busy rendering or querying.
internal sealed class MouseClickHook
{
    private const int WhMouseLl = 14;
    private const uint WmQuit = 0x0012;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmRButtonUp = 0x0205;
    private const uint PmNoRemove = 0;

    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public IntPtr Window;
        public uint Id;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public Point Cursor;
        public uint Private;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, HookProc callback, IntPtr module, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] private static extern int GetMessage(out Message message, IntPtr window, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out Message message, IntPtr window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint threadId, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

    private readonly Action<IntPtr, DateTimeOffset> _onClick;
    private readonly HookProc _callback;
    private readonly ManualResetEventSlim _ready = new(false);
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _hook;

    internal MouseClickHook(Action<IntPtr, DateTimeOffset> onClick)
    {
        _onClick = onClick;
        _callback = OnHook;
    }

    internal int? ThreadManagedId => _thread?.ManagedThreadId;

    internal bool Start()
    {
        if (_thread is not null) return _hook != IntPtr.Zero;
        _ready.Reset();
        _thread = new Thread(Run) { IsBackground = true, Name = "DevMemoir mouse hook" };
        _thread.Start();
        if (!_ready.Wait(TimeSpan.FromSeconds(2))) return false;
        if (_hook != IntPtr.Zero) return true;
        _thread.Join();
        _thread = null;
        return false;
    }

    internal void Stop()
    {
        if (_thread is null) return;
        if (!_ready.Wait(TimeSpan.FromSeconds(2)))
            throw new InvalidOperationException("Mouse hook thread did not initialize.");
        if (_threadId != 0 && !PostThreadMessage(_threadId, WmQuit, IntPtr.Zero, IntPtr.Zero))
            throw new InvalidOperationException("Mouse hook thread could not be stopped.");
        if (!_thread.Join(TimeSpan.FromSeconds(2)))
            throw new InvalidOperationException("Mouse hook thread did not stop.");
        _thread = null;
    }

    private void Run()
    {
        _threadId = GetCurrentThreadId();
        PeekMessage(out _, IntPtr.Zero, 0, 0, PmNoRemove); // Create the thread's message queue.
        _hook = SetWindowsHookEx(WhMouseLl, _callback, IntPtr.Zero, 0);
        _ready.Set();
        if (_hook == IntPtr.Zero) return;
        try
        {
            while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
        }
        finally
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
            _threadId = 0;
        }
    }

    private IntPtr OnHook(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && (message == (IntPtr)WmLButtonUp || message == (IntPtr)WmRButtonUp))
        {
            try { _onClick(GetForegroundWindow(), DateTimeOffset.UtcNow); }
            catch { /* Never let a UI shutdown race escape into the system hook. */ }
        }
        return CallNextHookEx(_hook, code, message, data);
    }
}
