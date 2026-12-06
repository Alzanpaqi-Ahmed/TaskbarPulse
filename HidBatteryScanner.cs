using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using HidSharp;
using HidSharp.Reports;

namespace TaskbarPulse;
internal static class HidBatteryScanner
{
    private const uint Strength=0x00060020,RelativeCharge=0x00850064,Charging=0x00850044;
    public static void RunWorker(string output)
    {
        var result=new HidScanResult(); var budget=Stopwatch.StartNew();
        void Save()
        {
            string temp=output+".tmp";
            File.WriteAllText(temp,JsonSerializer.Serialize(result)); File.Move(temp,output,true);
        }
        void Add(BatteryReading reading) { result.Readings.Add(reading); Save(); }
        Save();
        try
        {
            var devices=DeviceList.Local.GetHidDevices().OrderBy(d=>d.DevicePath,StringComparer.OrdinalIgnoreCase).ToArray();
            result.Log.Add($"HidSharp detected {devices.Length} HID interfaces."); Save();
            // Inventory every endpoint before bounded probes, so slow drivers cannot hide later receivers.
            var inventory=devices.Select(device=>
            {
                var state=PnpBatteryScanner.EndpointState(device.DevicePath);
                uint usage=0; string name="unknown";
                try { usage=HpDongleScanner.ReadTopLevelUsage(device.DevicePath); name=device.GetProductName(); }
                catch(Exception e) when(IsDeviceError(e)) { }
                string? parent=PnpBatteryScanner.UsbParent(device.DevicePath);
                return new { Device=device,State=state,Usage=usage,Name=name,Parent=parent,
                    Key=HpDongleScanner.ReceiverKey(parent,device.VendorID,device.ProductID,device.DevicePath) };
            }).ToArray();
            var groups=inventory.GroupBy(x=>x.Key).ToDictionary(g=>g.Key,g=>g.ToArray());
            foreach(var group in groups.Values)
            {
                bool composite=HpDongleScanner.IsCompositeReceiver(group.Where(x=>x.State.AllowsFreshHid).Select(x=>x.Usage));
                result.Log.Add($"Receiver group={group[0].Key} compositeMouseKeyboard={composite} endpoints={group.Length}; topology alone does not prove wireless/battery support.");
                foreach(var item in group)
                    result.Log.Add($"HID inventory VID={item.Device.VendorID:X4} PID={item.Device.ProductID:X4} ProductName={item.Name} UsagePage={item.Usage>>16:X4} Usage={item.Usage&65535:X4} IsConnected={item.State.IsConnected?.ToString() ?? "unknown"} ready={item.State.AllowsFreshHid} path={item.Device.DevicePath}");
            }
            Save();
            string cursorFile=Path.Combine(AppContext.BaseDirectory,".hid-scan-cursor"); int start=0;
            try { if(int.TryParse(File.ReadAllText(cursorFile),out int saved) && devices.Length>0) start=Math.Abs(saved%devices.Length); }
            catch(IOException) { } catch(UnauthorizedAccessException) { }
            for(int scanned=0;scanned<devices.Length;scanned++)
            {
                if(budget.Elapsed.TotalSeconds>=7) { result.Log.Add("HID scan budget reached; remaining devices deferred until next scan."); break; }
                int index=(start+scanned)%devices.Length; var device=devices[index];
                try { File.WriteAllText(cursorFile,((index+1)%devices.Length).ToString()); }
                catch(IOException) { } catch(UnauthorizedAccessException) { }
                string id=$"{device.VendorID:X4}:{device.ProductID:X4}";
                try
                {
                    string name; try { name=device.GetProductName(); } catch(Exception e) when(IsDeviceError(e)) { name=id; }
                    var connection=PnpBatteryScanner.EndpointState(device.DevicePath);
                    ReportDescriptor? descriptor=null;
                    try { descriptor=device.GetReportDescriptor(); }
                    catch(Exception e) when(IsDeviceError(e)) { result.Log.Add($"HID {id}: descriptor {e.GetType().Name}; native HID capabilities will be used."); }
                    uint usage=descriptor?.DeviceItems.SelectMany(d=>d.Usages.GetAllValues()).FirstOrDefault() ?? 0;
                    if(usage==0) usage=HpDongleScanner.ReadTopLevelUsage(device.DevicePath);
                    string? kind=DeviceBatteryScanner.Classify(name,usage);
                    result.Log.Add($"HID VID:PID={id} name={name} usage={usage>>16:X4}/{usage&65535:X4} IsConnected={connection.IsConnected?.ToString() ?? "unknown"} InterfacePresent={connection.Present} Status={(connection.StatusOk ? "OK" : "not OK")} path={device.DevicePath}"); Save();
                    var entry=inventory[index];
                    var owners=groups[entry.Key].Where(x=>x.State.AllowsFreshHid)
                        .Select(x=>x.Usage==0x00010002 ? "Mouse" : x.Usage==0x00010006 ? "Keyboard" : null)
                        .Where(x=>x!=null).Distinct().ToArray();
                    // An unlabelled battery on a composite mouse+keyboard receiver has no safe owner.
                    string? receiverKind=owners.Length==1 ? owners[0] : null;
                    HpDongleScanner.ProbeEndpoint(device,descriptor,connection,result.Log,Add,Save,receiverKind);
                    if(!connection.AllowsFreshHid) { result.Log.Add($"HID {id}: disconnected or not ready; battery=null."); Save(); continue; }
                    if(descriptor==null) { Save(); continue; }
                    var reports=descriptor.Reports.Where(r=>r.ReportType!=ReportType.Output && r.GetAllUsages().Any(IsBatteryUsage)).ToArray();
                    bool logitech=device.VendorID==0x046D && usage>>16>=0xFF00 && descriptor.OutputReports.Any(r=>r.ReportID is 0x10 or 0x11);
                    if(reports.Length==0 && !logitech)
                    {
                        result.Log.Add($"HID {id}: no descriptor-defined battery report; proprietary payloads remain diagnostic only.");
                        Save(); continue;
                    }
                    if(!device.TryOpen(out var opened)) { result.Log.Add($"HID {id}: interface unavailable or access denied."); continue; }
                    using var stream=opened; stream.ReadTimeout=100; stream.WriteTimeout=100;
                    int? percent=null; bool charging=false;
                    foreach(var report in reports.Take(4))
                    {
                        try
                        {
                            byte[] bytes=new byte[Math.Max(report.Length,report.ReportType==ReportType.Feature ? device.GetMaxFeatureReportLength() : device.GetMaxInputReportLength())];
                            bytes[0]=report.ReportID;
                            if(report.ReportType==ReportType.Feature) stream.GetFeature(bytes);
                            else
                            {
                                int length=stream.Read(bytes);
                                if(length<report.Length || bytes[0]!=report.ReportID) continue;
                            }
                            if(report.ReportType==ReportType.Feature) result.Log.Add($"HID {id} battery feature raw={Convert.ToHexString(bytes.AsSpan(0,Math.Min(64,bytes.Length)))}");
                            var decoded=DecodeStandardReport(report,bytes,result.Log,id);
                            if(decoded.Percentage.HasValue) percent=decoded.Percentage;
                            if(decoded.IsCharging.HasValue) charging=decoded.IsCharging.Value;
                        }
                        catch(Exception e) when(IsDeviceError(e)) { result.Log.Add($"HID {id} report={report.ReportID:X2}: {e.GetType().Name}"); }
                    }
                    if(kind!=null) Add(new(kind,name,percent,charging,"HID standard",device.DevicePath));
                    if(logitech) ScanLogitech(device,stream,descriptor,result.Log,Add,budget);
                }
                catch(Exception e) when(IsDeviceError(e)) { result.Log.Add($"HID {id}: {e.GetType().Name}: {e.Message}"); }
                Save();
            }
        }
        catch(Exception e) when(IsDeviceError(e)) { result.Log.Add("HID enumeration: "+e.Message); }
        Save();
    }
    internal static (int? Percentage,bool? IsCharging) DecodeStandardReport(Report report,byte[] bytes,List<string> log,string id)
    {
        int? percentage=null; bool? charging=null;
        report.Read(bytes,0,(DataValue value)=>
        {
            if(!value.IsValid || value.IsNull) return;
            foreach(uint field in value.Usages)
            {
                if(field is Strength or RelativeCharge)
                {
                    int raw=value.GetLogicalValue();
                    int scaled=(int)Math.Round(value.GetScaledValue(0,100));
                    if(scaled is >=0 and <=100) percentage=scaled;
                    log.Add($"HID {id} report={report.ReportID:X2} usage={field:X8} raw={raw} scaled={scaled}");
                }
                else if(field==Charging)
                { charging=value.GetLogicalValue()!=0; log.Add($"HID {id} chargingRaw={value.GetLogicalValue()}"); }
            }
        });
        return (percentage,charging);
    }
    private static bool IsBatteryUsage(uint usage) => usage is Strength or RelativeCharge or Charging;
    private static bool IsDeviceError(Exception e) => e is IOException or TimeoutException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception;
    internal static (int? Percentage,bool IsCharging) DecodeLogitech(byte[] reply)
    {
        if(reply.Length<7 || reply[4]>100 || reply[6]>4) return (null,false);
        return (reply[4],reply[6] is 1 or 2 or 4);
    }
    private static void ScanLogitech(HidDevice device,HidStream stream,ReportDescriptor descriptor,List<string> log,Action<BatteryReading> add,Stopwatch budget)
    {
        byte reportId=descriptor.OutputReports.Any(r=>r.ReportID==0x11) ? (byte)0x11 : (byte)0x10;
        foreach(byte slot in new byte[]{1,2,3,4,5,6,0xFF})
        {
            if(budget.Elapsed.TotalSeconds>=7) break;
            byte Feature(ushort id)
            {
                var reply=Request(stream,reportId,slot,0,0,(byte)(id>>8),(byte)id);
                return reply!=null ? reply[4] : (byte)0;
            }
            byte battery=Feature(0x1004); bool unified=battery!=0;
            if(battery==0) battery=Feature(0x1000);
            if(battery==0) continue;
            byte typeFeature=Feature(0x0005);
            var typeReply=typeFeature==0 ? null : Request(stream,reportId,slot,typeFeature,2);
            string? kind=typeReply==null ? DeviceBatteryScanner.Classify(device.GetProductName()) : typeReply[4] switch
            { 0 or 2=>"Keyboard",3 or 4 or 5=>"Mouse",_=>null };
            var status=Request(stream,reportId,slot,battery,unified ? (byte)1 : (byte)0);
            if(status==null) continue;
            var decoded=DecodeLogitech(status);
            log.Add($"HID++ VID:PID={device.VendorID:X4}:{device.ProductID:X4} slot={slot:X2} feature={(unified ? "1004" : "1000")} raw={Convert.ToHexString(status.AsSpan(4,Math.Min(4,status.Length-4)))} percentage={decoded.Percentage?.ToString() ?? "null"} charging={decoded.IsCharging} kind={kind ?? "unknown"}");
            if(kind!=null) add(new(kind,$"Logitech {kind} (slot {slot:X2})",decoded.Percentage,decoded.IsCharging,"HID++",device.DevicePath+"#"+slot));
        }
    }
    private static byte[]? Request(HidStream stream,byte reportId,byte slot,byte feature,byte function,params byte[] args)
    {
        byte[] request=new byte[reportId==0x11 ? 20 : 7];
        request[0]=reportId; request[1]=slot; request[2]=feature; request[3]=(byte)((function<<4)|0xA);
        Array.Copy(args,0,request,4,Math.Min(args.Length,request.Length-4));
        try
        {
            stream.Write(request); var timer=Stopwatch.StartNew();
            byte[] reply=new byte[Math.Max(20,stream.Device.GetMaxInputReportLength())];
            while(timer.ElapsedMilliseconds<180)
            {
                int length=stream.Read(reply);
                if(length<7 || reply[1]!=slot) continue;
                if(reply[2]==feature && reply[3]==request[3]) return reply.AsSpan(0,length).ToArray();
                if(reply[2] is 0x8F or 0xFF && reply[3]==feature) return null;
            }
        }
        catch(Exception e) when(IsDeviceError(e)) { }
        return null;
    }
}
