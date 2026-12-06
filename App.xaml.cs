using System;
using System.Threading;
using System.Windows;

namespace TaskbarPulse;
public partial class App : Application
{
    private Mutex? _instance;
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if(e.Args.Length==2 && e.Args[0]=="--hid-scan")
        {
            try { Native.LimitWorkingSet(); HidBatteryScanner.RunWorker(e.Args[1]); Shutdown(0); }
            catch { Shutdown(1); }
            return;
        }
        System.Runtime.GCSettings.LatencyMode=System.Runtime.GCLatencyMode.Interactive;
        // A tiny static transparent strip does not need a dedicated WPF GPU render target.
        System.Windows.Media.RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
        DispatcherUnhandledException += (_, args) =>
        {
            System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory,"startup-error.txt"),args.Exception.ToString());
            args.Handled=true; Shutdown(1);
        };
        if (Array.IndexOf(e.Args, "--self-test") >= 0)
        {
            try { SelfTests.Run(); Shutdown(0); }
            catch (Exception ex) { System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "self-test-error.txt"), ex.ToString()); Shutdown(1); }
            return;
        }
        bool verify = Array.IndexOf(e.Args,"--verify") >= 0;
        bool measure = Array.IndexOf(e.Args,"--measure") >= 0;
        if (Array.IndexOf(e.Args,"--replace")>=0 || (!verify && !measure))
        {
            int closed=Native.ClosePreviousInstances();
            await System.Threading.Tasks.Task.Delay(1500);
            System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory,"launch-status.json"),System.Text.Json.JsonSerializer.Serialize(new { PreviousWindowsClosed=closed,Pid=Environment.ProcessId }));
        }
        _instance = new Mutex(true, verify || measure ? @"Local\TaskbarPulseVerification" : @"Local\TaskbarPulse", out bool first);
        if (!first) { Shutdown(); return; }
        try { MainWindow = new MainWindow(verify,measure); MainWindow.Show(); }
        catch (Exception ex) { System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory,"startup-error.txt"),ex.ToString()); Shutdown(1); }
    }
    protected override void OnExit(ExitEventArgs e) { _instance?.Dispose(); base.OnExit(e); }
}
