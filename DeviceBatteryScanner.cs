using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace TaskbarPulse;
public sealed class HidScanResult
{
    public List<BatteryReading> Readings { get; set; }=new();
    public List<string> Log { get; set; }=new();
}
public static class DeviceBatteryScanner
{
    private static readonly object LogGate=new();
    private static string[] _lastHidLog=Array.Empty<string>();
    private static DateTimeOffset _lastHidTime;
    public static (int? Percentage,bool IsCharging) DecodeWindowsCharging(int? raw) => raw switch
    {
        >=0 and <=100 => (raw,false), >=101 and <=200 => (raw-100,true), _ => (null,false)
    };
    public static string? Classify(string name,uint usage=0)
    {
        if(usage==0x00010002) return "Mouse";
        if(usage is 0x00010006 or 0x00010007) return "Keyboard";
        if(usage is 0x000B0005 or 0x000B0006) return "Headset";
        string n=name.ToLowerInvariant();
        return n.Contains("keyboard") || n.Contains("numpad") ? "Keyboard"
            : n.Contains("mouse") || n.Contains("trackball") ? "Mouse"
            : n.Contains("headset") || n.Contains("headphone") || n.Contains("earbud") || n.Contains("hands-free") || n.Contains("stereo") ? "Headset" : null;
    }
    internal static bool EndpointConnected(string path,WindowsBatterySnapshot snapshot) =>
        snapshot.Devices.TryGetValue(PnpBatteryScanner.NormalizeId(path),out var device) && device.AllowsFreshHid;
    public static IReadOnlyList<BatteryReading> Scan() => Scan(null);
    internal static IReadOnlyList<BatteryReading> Scan(Action<WindowsBatterySnapshot>? windowsReady)
    {
        var first=PnpBatteryScanner.ReadSnapshot();
        windowsReady?.Invoke(first); // Publish connection changes before any driver probe.
        WriteDiagnostics(first);
        var hidReadings=new List<BatteryReading>(); var hidLog=new List<string>();
        string resultPath=Path.Combine(AppContext.BaseDirectory,".hid-scan-"+Guid.NewGuid().ToString("N")+".json");
        try
        {
            using var worker=Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"TaskbarPulse.exe"))
            { UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,ArgumentList={"--hid-scan",resultPath} });
            if(worker!=null && !worker.WaitForExit(10000))
            { worker.Kill(true); worker.WaitForExit(1000); hidLog.Add("HID worker timed out at 10s; completed results were retained."); }
            if(File.Exists(resultPath))
            {
                var hid=JsonSerializer.Deserialize<HidScanResult>(File.ReadAllText(resultPath));
                if(hid!=null) { hidReadings.AddRange(hid.Readings); hidLog.AddRange(hid.Log); }
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or JsonException or InvalidOperationException)
        { hidLog.Add("HID worker: "+e.Message); }
        finally { try { File.Delete(resultPath); File.Delete(resultPath+".tmp"); } catch(IOException) { } catch(UnauthorizedAccessException) { } }
        // A headset may disconnect while GetFeature is in progress. Never merge the
        // earlier Windows snapshot back into the display after a slow driver call.
        var current=PnpBatteryScanner.ReadSnapshot(); windowsReady?.Invoke(current);
        var readings=new List<BatteryReading>(current.Readings);
        readings.AddRange(hidReadings.Where(r=>r.IsConnected && EndpointConnected(r.DeviceId,current)));
        var selected=new List<BatteryReading>();
        foreach(string kind in new[]{"Mouse","Keyboard","Headset"})
        {
            var chosen=readings.Where(r=>r.Kind==kind && r.IsConnected && r.Percentage is >=1 and <=100)
                .OrderByDescending(r=>r.IsCharging).ThenByDescending(r=>r.Source.StartsWith("HID",StringComparison.Ordinal)).FirstOrDefault();
            selected.Add(chosen ?? new BatteryReading(kind,kind,null,IsConnected:false));
            hidLog.Add($"Selected {kind}: name={chosen?.Name ?? "none"} percentage={chosen?.Percentage?.ToString() ?? "null"} IsConnected={chosen?.IsConnected ?? false} charging={chosen?.IsCharging ?? false} source={chosen?.Source ?? "none"}");
        }
        WriteDiagnostics(current,hidLog);
        return selected;
    }
    internal static void WriteDiagnostics(WindowsBatterySnapshot snapshot,IEnumerable<string>? hidLog=null)
    {
        lock(LogGate)
        {
            if(hidLog!=null) { _lastHidLog=hidLog.ToArray(); _lastHidTime=DateTimeOffset.Now; }
            var log=new List<string> { $"Battery connection refresh {DateTimeOffset.Now:O}",
                "PnP cache requires IsConnected=true AND native Status=OK. Unknown states are hidden.",
                "Ordinary keyboard/mouse/consumer input packets are not captured. Raw OEM feature/vendor reports are local diagnostics only." };
            log.AddRange(snapshot.Log);
            log.Add($"Last HID probe: {(_lastHidTime==default ? "not yet completed" : _lastHidTime.ToString("O"))}");
            log.AddRange(_lastHidLog);
            foreach(string name in new[]{"battery_debug.txt","battery_scan.log"})
            {
                string path=Path.Combine(AppContext.BaseDirectory,name),temp=path+".tmp";
                try { File.WriteAllLines(temp,log); File.Move(temp,path,true); }
                catch(IOException) { } catch(UnauthorizedAccessException) { }
            }
        }
    }
}
