using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Automation;

namespace TaskbarPulse;
internal static class TaskbarPlacement
{
    public static int LeftOfTray(int trayLeft,int width) => trayLeft-width-8;
    public static int FreeSpace(int trayLeft,int appRight) => trayLeft-appRight-16;
    public static bool NeedsCompact(int trayLeft,int width,int appRight) => width>FreeSpace(trayLeft,appRight);
    internal sealed record ButtonProbe(string Id,string Class,bool IsApp,bool Offscreen,int Left,int Right);
    internal sealed record Snapshot(bool Known,int AppCount,int RightmostAppRight,int TrayLeft,long SampledAt,string Status,ButtonProbe[] Buttons)
    {
        public int FreeSpace => TaskbarPlacement.FreeSpace(TrayLeft,RightmostAppRight);
    }
    private static bool IsAppContainer(string id,string cls) =>
        cls.Contains("TaskList",StringComparison.OrdinalIgnoreCase) ||
        id.Contains("TaskbarRepeater",StringComparison.OrdinalIgnoreCase) ||
        id.Contains("TaskList",StringComparison.OrdinalIgnoreCase);
    internal static bool Excluded(string id,string cls,string name)
    {
        string identity=id+" "+cls;
        if(identity.Contains("StartButton",StringComparison.OrdinalIgnoreCase) || identity.Contains("Search",StringComparison.OrdinalIgnoreCase)
            || identity.Contains("Widget",StringComparison.OrdinalIgnoreCase) || identity.Contains("TaskView",StringComparison.OrdinalIgnoreCase)
            || identity.Contains("TrayNotify",StringComparison.OrdinalIgnoreCase) || identity.Contains("SystemTray",StringComparison.OrdinalIgnoreCase)) return true;
        return name.Trim().ToLowerInvariant() is "start" or "search" or "widgets" or "task view" or "ابدأ" or "بحث";
    }
    internal static int Rightmost(IEnumerable<ButtonProbe> buttons,int taskbarLeft,int trayLeft) =>
        buttons.Where(b=>b.IsApp && !b.Offscreen && b.Left<trayLeft && b.Right>b.Left)
            .Select(b=>b.Right).DefaultIfEmpty(taskbarLeft).Max();
    private static bool InAppList(AutomationElement button,AutomationElement root,string id,string cls)
    {
        if(id.StartsWith("Appid:",StringComparison.OrdinalIgnoreCase) || id.StartsWith("AppId_",StringComparison.OrdinalIgnoreCase) || IsAppContainer(id,cls)) return true;
        var parent=TreeWalker.ControlViewWalker.GetParent(button);
        for(int depth=0;parent!=null && depth<12;depth++)
        {
            if(Automation.Compare(parent,root)) break;
            var info=parent.Current;
            if(info.ClassName=="TrayNotifyWnd" || info.AutomationId.Contains("SystemTray",StringComparison.OrdinalIgnoreCase)) return false;
            if(IsAppContainer(info.AutomationId,info.ClassName)) return true;
            parent=TreeWalker.ControlViewWalker.GetParent(parent);
        }
        return false;
    }
    internal static Snapshot ReadSnapshot(IntPtr taskbar,int taskbarLeft,int taskbarTop,int taskbarBottom,int trayLeft)
    {
        var probes=new List<ButtonProbe>();
        try
        {
            var root=AutomationElement.FromHandle(taskbar);
            var cache=new CacheRequest { TreeScope=TreeScope.Element };
            foreach(var property in new[]{AutomationElement.AutomationIdProperty,AutomationElement.ClassNameProperty,AutomationElement.NameProperty,
                AutomationElement.IsOffscreenProperty,AutomationElement.BoundingRectangleProperty}) cache.Add(property);
            AutomationElementCollection buttons;
            using(cache.Activate()) buttons=root.FindAll(TreeScope.Descendants,new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.ListItem)));
            foreach(AutomationElement button in buttons)
            {
                try
                {
                    var info=button.Cached; var rect=info.BoundingRectangle;
                    bool relevant=!rect.IsEmpty && rect.Width>0 && rect.Bottom>taskbarTop && rect.Top<taskbarBottom && rect.Left<trayLeft;
                    bool app=relevant && !Excluded(info.AutomationId,info.ClassName,info.Name) && InAppList(button,root,info.AutomationId,info.ClassName);
                    probes.Add(new(info.AutomationId,info.ClassName,app,info.IsOffscreen || !relevant,(int)Math.Floor(rect.IsEmpty ? 0 : rect.Left),(int)Math.Ceiling(rect.IsEmpty ? 0 : rect.Right)));
                }
                catch(ElementNotAvailableException) { }
            }
            int count=probes.Count(b=>b.IsApp && !b.Offscreen);
            return new(count>0,count,Rightmost(probes,taskbarLeft,trayLeft),trayLeft,Stopwatch.GetTimestamp(),count>0 ? "Actual app button bounds" : "No confirmed app buttons; safe fallback",probes.ToArray());
        }
        catch(Exception e) when(e is ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return new(false,0,taskbarLeft,trayLeft,Stopwatch.GetTimestamp(),e.GetType().Name,probes.ToArray()); }
    }

    // All UIA queries use one MTA thread. The WPF thread
    // only consumes value snapshots; a slow provider never blocks drawing or input.
    internal sealed class AppButtonMonitor : IDisposable
    {
        private readonly object _gate=new();
        private readonly AutoResetEvent _wake=new(false);
        private readonly Thread _worker;
        private (IntPtr Window,int Left,int Top,int Bottom,int TrayLeft) _frame;
        private Snapshot? _snapshot;
        private long _generation;
        private bool _disposed,_requested;
        public event Action? Changed;
        public AppButtonMonitor()
        {
            _worker=new Thread(Work) { IsBackground=true,Name="Taskbar app button monitor" };
            _worker.SetApartmentState(ApartmentState.MTA); _worker.Start();
        }
        public Snapshot? Current
        {
            get { lock(_gate) return _snapshot!=null && Stopwatch.GetElapsedTime(_snapshot.SampledAt)<TimeSpan.FromSeconds(10) ? _snapshot : null; }
        }
        public void Request(IntPtr taskbar,int left,int top,int bottom,int trayLeft)
        {
            lock(_gate)
            {
                if(_disposed) return;
                var frame=(taskbar,left,top,bottom,trayLeft);
                if(_frame!=frame) { _frame=frame; _snapshot=null; _generation++; }
                else if(!_requested && _snapshot!=null && Stopwatch.GetElapsedTime(_snapshot.SampledAt)<TimeSpan.FromSeconds(2)) return;
                _requested=true; _wake.Set();
            }
        }
        public void Invalidate()
        {
            lock(_gate) { if(_disposed) return; _generation++; _snapshot=null; _requested=true; _wake.Set(); }
            Changed?.Invoke();
        }
        private void Work()
        {
            try
            {
                while(true)
                {
                    _wake.WaitOne();
                    // Coalesce Explorer layout bursts before touching its provider.
                    Thread.Sleep(150);
                    (IntPtr Window,int Left,int Top,int Bottom,int TrayLeft) frame; long generation;
                    lock(_gate) { if(_disposed) return; if(!_requested) continue; _requested=false; frame=_frame; generation=_generation; }
                    if(frame.Window==IntPtr.Zero) continue;
                    Snapshot snapshot=ReadSnapshot(frame.Window,frame.Left,frame.Top,frame.Bottom,frame.TrayLeft);
                    lock(_gate)
                    {
                        if(_disposed) return;
                        if(_generation!=generation) { _requested=true; _wake.Set(); continue; }
                        _snapshot=snapshot;
                    }
                    Changed?.Invoke();
                }
            }
            finally { _wake.Dispose(); }
        }
        public void Dispose() { lock(_gate) { if(_disposed) return; _disposed=true; _wake.Set(); } }
    }
}
