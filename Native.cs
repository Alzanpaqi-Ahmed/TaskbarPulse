using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace TaskbarPulse;
internal static class Native
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] private struct DeviceInterfaceFilter
    { public uint Size,Type,Reserved; public Guid ClassGuid; public char Name; }
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern IntPtr RegisterDeviceNotificationW(IntPtr recipient,ref DeviceInterfaceFilter filter,uint flags);
    [DllImport("user32.dll")] internal static extern bool UnregisterDeviceNotification(IntPtr notification);
    internal static IntPtr RegisterHardwareNotifications(IntPtr hwnd)
    {
        var filter=new DeviceInterfaceFilter { Size=(uint)Marshal.SizeOf<DeviceInterfaceFilter>(),Type=5 };
        return RegisterDeviceNotificationW(hwnd,ref filter,4); // ALL_INTERFACE_CLASSES
    }
    [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { public uint Size,Tick; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor,Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr monitor,ref MonitorInfo info);
    internal static Rect ScreenBounds(IntPtr hwnd)
    {
        var info=new MonitorInfo { Size=Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfoW(MonitorFromWindow(hwnd,2),ref info) ? info.Monitor : default;
    }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput input);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] internal static extern IntPtr FindWindow(string cls,string? title);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] internal static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string? cls,string? title);
    internal static IntPtr FindDescendant(IntPtr parent,string cls,int depth=0)
    {
        if(depth>8) return IntPtr.Zero;
        var direct=FindWindowEx(parent,IntPtr.Zero,cls,null);
        if(direct!=IntPtr.Zero) return direct;
        for(var child=FindWindowEx(parent,IntPtr.Zero,null,null);child!=IntPtr.Zero;child=FindWindowEx(parent,child,null,null))
        { var found=FindDescendant(child,cls,depth+1); if(found!=IntPtr.Zero) return found; }
        return IntPtr.Zero;
    }
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")] private static extern IntPtr GetWindowLong64(IntPtr hwnd,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")] private static extern IntPtr SetWindowLong64(IntPtr hwnd,int index,IntPtr value);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] private static extern int GetWindowLong32(IntPtr hwnd,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongW")] private static extern int SetWindowLong32(IntPtr hwnd,int index,int value);
    [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool SetProcessWorkingSetSize(IntPtr process,IntPtr minimum,IntPtr maximum);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool SetProcessWorkingSetSizeEx(IntPtr process,IntPtr minimum,IntPtr maximum,uint flags);
    internal static bool LimitWorkingSet() => SetProcessWorkingSetSizeEx(GetCurrentProcess(),new IntPtr(1024*1024),new IntPtr(24*1024*1024),0x6);
    private delegate bool EnumWindowProc(IntPtr hwnd,IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowProc callback,IntPtr parameter);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hwnd,System.Text.StringBuilder title,int count);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassNameW(IntPtr hwnd,System.Text.StringBuilder name,int count);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    private delegate void WinEventProc(IntPtr hook,uint evt,IntPtr hwnd,int objectId,int childId,uint thread,uint time);
    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint first,uint last,IntPtr module,WinEventProc callback,uint process,uint thread,uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent,IntPtr child);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd,uint flags);
    internal sealed class TaskbarChangeEvents : IDisposable
    {
        private readonly WinEventProc _handler;
        private readonly Action _changed;
        private IntPtr _objects,_foreground;
        public TaskbarChangeEvents(Action changed)
        {
            _changed=changed; _handler=OnEvent;
            // Installed on the WPF thread so out-of-context events have a message pump.
            _objects=SetWinEventHook(0x8000,0x800C,IntPtr.Zero,_handler,0,0,2);
            _foreground=SetWinEventHook(3,3,IntPtr.Zero,_handler,0,0,2);
        }
        private void OnEvent(IntPtr hook,uint evt,IntPtr hwnd,int objectId,int childId,uint thread,uint time)
        {
            if(hwnd==IntPtr.Zero) return;
            if(evt==3) { _changed(); return; }
            var tray=FindWindow("Shell_TrayWnd",null);
            if(hwnd==tray || IsChild(tray,hwnd))
            {
                // Ignore focus, selection, badge/name and hot-track state updates.
                if(evt is 0x8000 or 0x8001 or 0x8002 or 0x8003 or 0x8004 or 0x800B) _changed();
                return;
            }
            // Hidden COM/UIA helper windows are not taskbar applications. Their
            // creation/destruction can otherwise invalidate the scan that created them.
            if(objectId==0 && childId==0 && evt is 0x8002 or 0x8003 && GetAncestor(hwnd,2)==hwnd)
            {
                var cls=new System.Text.StringBuilder(256); GetClassNameW(hwnd,cls,256);
                if(cls.ToString() is "tooltips_class32" or "Xaml_WindowedPopupClass") return;
                long style=IntPtr.Size==8 ? GetWindowLong64(hwnd,-20).ToInt64() : GetWindowLong32(hwnd,-20);
                if((style&0x80)!=0) return;
                _changed();
            }
        }
        public void Dispose()
        {
            if(_objects!=IntPtr.Zero) UnhookWinEvent(_objects);
            if(_foreground!=IntPtr.Zero) UnhookWinEvent(_foreground);
            _objects=_foreground=IntPtr.Zero;
        }
    }
    [DllImport("user32.dll",SetLastError=true)] private static extern bool PostMessageW(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);
    internal static int ClosePreviousInstances()
    {
        int closed=0;
        EnumWindows((hwnd,_) =>
        {
            var title=new System.Text.StringBuilder(256); GetWindowTextW(hwnd,title,256);
            if (title.ToString()!="TaskbarPulse") return true;
            GetWindowThreadProcessId(hwnd,out uint pid);
            if(pid==(uint)Environment.ProcessId) return true;
            try
            {
                using var process=System.Diagnostics.Process.GetProcessById((int)pid);
                if(process.ProcessName=="TaskbarPulse" && PostMessageW(hwnd,0x10,IntPtr.Zero,IntPtr.Zero)) closed++;
            }
            catch(System.ComponentModel.Win32Exception)
            {
                // A restricted launcher can see a window without process-query rights.
                // Verify the WPF application class before requesting its normal close.
                var cls=new System.Text.StringBuilder(256); GetClassNameW(hwnd,cls,256);
                if(cls.ToString().StartsWith("HwndWrapper[TaskbarPulse;",StringComparison.Ordinal) && PostMessageW(hwnd,0x10,IntPtr.Zero,IntPtr.Zero)) closed++;
            }
            catch(ArgumentException) { }
            return true;
        },IntPtr.Zero);
        return closed;
    }
    internal static bool TrimStartupWorkingSet() => SetProcessWorkingSetSize(GetCurrentProcess(),new IntPtr(-1),new IntPtr(-1));
    public static TimeSpan IdleTime()
    {
        var info=new LastInput { Size=(uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount-info.Tick)) : TimeSpan.FromMinutes(3);
    }
    public static void SetToolWindow(IntPtr hwnd)
    {
        long style = IntPtr.Size==8 ? GetWindowLong64(hwnd,-20).ToInt64() : GetWindowLong32(hwnd,-20);
        style = (style | 0x80 | 0x08000000) & ~0x40000L; // TOOLWINDOW | NOACTIVATE, no APPWINDOW
        if (IntPtr.Size==8) SetWindowLong64(hwnd,-20,new IntPtr(style)); else SetWindowLong32(hwnd,-20,(int)style);
    }
}
