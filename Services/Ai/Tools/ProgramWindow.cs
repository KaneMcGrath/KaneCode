using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace KaneCode.Services.Ai.Tools;

/// <summary>Targets only visible windows of the project process started by dotnet run.</summary>
internal sealed class ProgramWindow(nint window, int processId)
{
    public static ProgramWindow Find(int launcher, string project)
    {
        HashSet<int> children = new();
        using SafeFileHandle snapshot = CreateToolhelp32Snapshot(2, 0); // TH32CS_SNAPPROCESS
        ProcessEntry entry = new() { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (snapshot.IsInvalid || !Process32FirstW(snapshot, ref entry))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        do
        {
            if (entry.Parent == launcher) children.Add(entry.Id);
        } while (Process32NextW(snapshot, ref entry));

        string directory = Path.GetDirectoryName(project)! + Path.DirectorySeparatorChar;
        ProgramWindow? found = null;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out int pid);
            if (!children.Contains(pid) || !IsWindowVisible(hwnd) || !IsWindowEnabled(hwnd) || IsIconic(hwnd))
                return true;
            try
            {
                using Process child = Process.GetProcessById(pid);
                string? exe = child.MainModule?.FileName;
                // A framework-dependent project can be hosted by the same dotnet executable as the launcher.
                using Process cli = Process.GetProcessById(launcher);
                if (exe is null || (!exe.StartsWith(directory, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(exe, cli.MainModule?.FileName, StringComparison.OrdinalIgnoreCase)))
                    return true;
                found = new ProgramWindow(hwnd, pid);
                return false;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
            {
                return true;
            }
        }, 0);
        return found ?? throw new InvalidOperationException("No visible program window is ready. Check program_status and retry after startup or restore the app.");
    }

    private void Verify(nint hwnd)
    {
        GetWindowThreadProcessId(hwnd, out int pid);
        if (pid != processId || (hwnd != window && !IsChild(window, hwnd)))
            throw new InvalidOperationException("The program window changed. Capture a fresh screenshot.");
    }

    private Rect Bounds()
    {
        Verify(window);
        if (!GetClientRect(window, out Rect rect) || rect.Right <= 0 || rect.Bottom <= 0)
            throw new InvalidOperationException("The program has no visible client area.");
        return rect;
    }

    public ToolCallResult Capture()
    {
        Rect rect = Bounds();
        if ((long)rect.Right * rect.Bottom > 32_000_000)
            return ToolCallResult.Fail("The program window is too large to capture.");
        using Bitmap bitmap = new(rect.Right, rect.Bottom, PixelFormat.Format24bppRgb);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            nint dc = graphics.GetHdc();
            try
            {
                Verify(window);
                if (!PrintWindow(window, dc, 3)) // PW_CLIENTONLY | PW_RENDERFULLCONTENT
                    return ToolCallResult.Fail("Windows could not capture the program window.");
            }
            finally { graphics.ReleaseHdc(dc); }
        }
        using MemoryStream stream = new();
        bitmap.Save(stream, ImageFormat.Png);
        return ToolCallResult.Ok($"Program client area: {rect.Right} × {rect.Bottom} pixels.") with
        {
            Image = new AiChatImagePart(Convert.ToBase64String(stream.GetBuffer(), 0, (int)stream.Length), "image/png")
        };
    }

    public void Click(int x, int y)
    {
        Rect rect = Bounds();
        if (x < 0 || y < 0 || x >= rect.Right || y >= rect.Bottom)
            throw new ArgumentOutOfRangeException(nameof(x), "Click coordinates must fall inside the program client area.");
        Point screen = new(x, y);
        if (GetForegroundWindow() != window)
            SetForegroundWindow(window);
        if (!ClientToScreen(window, ref screen) || GetForegroundWindow() != window)
            throw new InvalidOperationException("Bring the program window to the foreground and retry the click.");
        Verify(WindowFromPoint(screen));
        if (!SetCursorPos(screen.X, screen.Y))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (!GetCursorPos(out Point cursor) || cursor != screen)
            throw new InvalidOperationException("The pointer moved outside the requested position.");
        Verify(WindowFromPoint(cursor));
        SendPair(new NativeInput { MouseFlags = 2 }, new NativeInput { MouseFlags = 4 });
    }

    private nint FocusedControl()
    {
        Verify(window);
        uint thread = GetWindowThreadProcessId(window, out _);
        GuiThreadInfo info = new() { Size = Marshal.SizeOf<GuiThreadInfo>() };
        if (thread != 0 && GetGUIThreadInfo(thread, ref info) && info.Focus != 0)
        {
            Verify(info.Focus);
            return info.Focus;
        }
        return window;
    }

    public void Type(string text, CancellationToken cancellationToken)
    {
        nint target = FocusedControl();
        foreach (char character in text)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // WPF text composition requires keyboard input through the OS input queue.
            Verify(target);
            if (GetForegroundWindow() != window || FocusedControl() != target)
                throw new InvalidOperationException("Program focus changed. Retry text input after focusing the intended control.");
            SendPair(new NativeInput { Type = 1, Scan = character, KeyFlags = 4 },
                new NativeInput { Type = 1, Scan = character, KeyFlags = 6 });
        }
    }

    public void Key(string? name)
    {
        int key = name switch
        {
            "Backspace" => 8, "Tab" => 9, "Enter" => 13, "Escape" => 27, "Space" => 32,
            "End" => 35, "Home" => 36, "Left" => 37, "Up" => 38, "Right" => 39, "Down" => 40,
            "Delete" => 46, _ => throw new ArgumentException("Unknown navigation key.")
        };
        Verify(FocusedControl());
        uint flags = key >= 35 ? 1u : 0u; // KEYEVENTF_EXTENDEDKEY
        SendPair(new NativeInput { Type = 1, VirtualKey = (ushort)key, KeyFlags = flags },
            new NativeInput { Type = 1, VirtualKey = (ushort)key, KeyFlags = flags | 2 });
    }

    private void SendPair(NativeInput down, NativeInput up)
    {
        Verify(window);
        GuiThreadInfo info = new() { Size = Marshal.SizeOf<GuiThreadInfo>() };
        if (GetForegroundWindow() != window || !GetGUIThreadInfo(0, ref info) || info.Active != window)
            throw new InvalidOperationException("The program must have focus to receive input.");
        if (info.Focus != 0) Verify(info.Focus);
        if (info.Capture != 0) Verify(info.Capture);
        // Held modifiers could turn a navigation key into a desktop shortcut.
        if (IsPressed(0x10) || IsPressed(0x11) || IsPressed(0x12) || IsPressed(0x5B) || IsPressed(0x5C))
            throw new InvalidOperationException("Release held keyboard modifiers before sending program input.");
        if (SendInput(2, [down, up], Marshal.SizeOf<NativeInput>()) != 2)
            throw new InvalidOperationException("Windows could not deliver input to the program.");
    }

    private static bool IsPressed(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    // Win32 INPUT contains a union sized for MOUSEINPUT. KaneCode targets x64.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct NativeInput
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort VirtualKey;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint KeyFlags;
        [FieldOffset(20)] public uint MouseFlags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage;
        public int Id;
        public nuint Heap;
        public uint Module, Threads;
        public int Parent, Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Exe;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Rect CaretRect;
    }
    [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] private static extern uint SendInput(uint count, NativeInput[] input, int size);
    private delegate bool EnumCallback(nint window, nint data);
    [DllImport("kernel32", SetLastError = true)] private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint id);
    [DllImport("kernel32", ExactSpelling = true, SetLastError = true)] private static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32", ExactSpelling = true)] private static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("user32")] private static extern bool EnumWindows(EnumCallback callback, nint data);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] private static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32")] private static extern bool IsChild(nint parent, nint child);
    [DllImport("user32")] private static extern bool GetClientRect(nint hwnd, out Rect rect);
    [DllImport("user32")] private static extern bool PrintWindow(nint hwnd, nint dc, uint flags);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32")] private static extern bool ClientToScreen(nint hwnd, ref Point point);
    [DllImport("user32")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32", SetLastError = true)] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
}
