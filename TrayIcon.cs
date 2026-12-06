using System;
using System.IO;
using System.Runtime.InteropServices;

namespace TaskbarPulse;
// Native notification-area icon: avoids loading Windows Forms and System.Drawing.
internal sealed class TrayIcon : IDisposable
{
    internal const int CallbackMessage=0x8000+42;
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct NotifyData
    {
        public uint Size; public IntPtr Window; public uint Id,Flags,Callback; public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Tip;
        public uint State,StateMask;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] public string Info;
        public uint Timeout;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] public string InfoTitle;
        public uint InfoFlags; public Guid Guid; public IntPtr BalloonIcon;
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint message,ref NotifyData data);
    [DllImport("user32.dll")] private static extern IntPtr CreateIconFromResourceEx(byte[] data,uint length,bool icon,uint version,int width,int height,uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    private NotifyData _data;
    private bool _attached;
    public TrayIcon()
    {
        using var stream=new MemoryStream(); using var writer=new BinaryWriter(stream);
        writer.Write(40); writer.Write(16); writer.Write(32); writer.Write((ushort)1); writer.Write((ushort)32);
        writer.Write(0); writer.Write(1024); writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
        for(int y=0;y<16;y++) for(int x=0;x<16;x++)
        {
            double r=Math.Sqrt(Math.Pow(x-7.5,2)+Math.Pow(y-7.5,2));
            writer.Write((byte)247); writer.Write((byte)245); writer.Write((byte)245); writer.Write((byte)(r>=4.8 && r<=7 ? 255 : 0));
        }
        writer.Write(new byte[64]); byte[] dib=stream.ToArray();
        _data=new NotifyData { Size=(uint)Marshal.SizeOf<NotifyData>(),Id=1,Flags=7,Callback=CallbackMessage,
            Icon=CreateIconFromResourceEx(dib,(uint)dib.Length,true,0x00030000,16,16,0),
            Tip="TaskbarPulse — Right-click for settings",Info="",InfoTitle="" };
    }
    public void Attach(IntPtr hwnd) { _data.Window=hwnd; _attached=Shell_NotifyIconW(0,ref _data); }
    public void Dispose()
    {
        if(_attached) Shell_NotifyIconW(2,ref _data);
        if(_data.Icon!=IntPtr.Zero) DestroyIcon(_data.Icon);
        _data.Icon=IntPtr.Zero; _attached=false;
    }
}
