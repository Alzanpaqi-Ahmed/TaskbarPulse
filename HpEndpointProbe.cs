using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using HidSharp;
using HidSharp.Reports;
using Microsoft.Win32.SafeHandles;

namespace TaskbarPulse;
public static partial class HpDongleScanner
{
    [StructLayout(LayoutKind.Sequential)] private struct HidCaps
    {
        public ushort Usage,UsagePage,InputLength,OutputLength,FeatureLength;
        [MarshalAs(UnmanagedType.ByValArray,SizeConst=17)] public ushort[] Reserved;
        public ushort LinkNodes,InputButtons,InputValues,InputIndices,OutputButtons,OutputValues,OutputIndices,FeatureButtons,FeatureValues,FeatureIndices;
    }
    private sealed record Field(ushort Page,byte ReportId,ushort Link,ushort LinkUsage,ushort LinkPage,ushort MinimumUsage,ushort MaximumUsage,int LogicalMin,int LogicalMax,bool Button);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("hid.dll",SetLastError=true)] [return: MarshalAs(UnmanagedType.U1)] private static extern bool HidD_GetPreparsedData(SafeFileHandle device,out IntPtr data);
    [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)] private static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data,out HidCaps caps);
    [DllImport("hid.dll")] private static extern int HidP_GetValueCaps(int type,IntPtr caps,ref ushort count,IntPtr data);
    [DllImport("hid.dll")] private static extern int HidP_GetButtonCaps(int type,IntPtr caps,ref ushort count,IntPtr data);
    [DllImport("hid.dll",SetLastError=true)] [return: MarshalAs(UnmanagedType.U1)] private static extern bool HidD_GetFeature(SafeFileHandle device,byte[] report,int length);
    [DllImport("hid.dll")] private static extern int HidP_GetUsageValue(int type,ushort page,ushort link,ushort usage,out uint value,IntPtr data,byte[] report,uint length);
    [DllImport("hid.dll")] private static extern int HidP_GetUsages(int type,ushort page,ushort link,[Out] ushort[] usages,ref uint count,IntPtr data,byte[] report,uint length);
    private const int HidSuccess=0x00110000;
    private static List<Field> Fields(IntPtr preparsed,ushort count,bool buttons)
    {
        var fields=new List<Field>(); if(count==0 || count>512) return fields;
        IntPtr memory=Marshal.AllocHGlobal(count*72);
        try
        {
            int result=buttons ? HidP_GetButtonCaps(2,memory,ref count,preparsed) : HidP_GetValueCaps(2,memory,ref count,preparsed);
            if(result!=HidSuccess) return fields;
            for(int i=0;i<count;i++)
            {
                IntPtr item=IntPtr.Add(memory,i*72);
                ushort U16(int offset)=>(ushort)Marshal.ReadInt16(item,offset);
                bool range=Marshal.ReadByte(item,12)!=0;
                fields.Add(new(U16(0),Marshal.ReadByte(item,2),U16(6),U16(8),U16(10),U16(56),range ? U16(58) : U16(56),buttons ? 0 : Marshal.ReadInt32(item,40),buttons ? 1 : Marshal.ReadInt32(item,44),buttons));
            }
        }
        finally { Marshal.FreeHGlobal(memory); }
        return fields;
    }
    internal static uint ReadTopLevelUsage(string path)
    {
        using var handle=CreateFileW(path,0,3,IntPtr.Zero,3,0,IntPtr.Zero);
        if(handle.IsInvalid || !HidD_GetPreparsedData(handle,out IntPtr data)) return 0;
        try { return HidP_GetCaps(data,out var caps)==HidSuccess ? ((uint)caps.UsagePage<<16)|caps.Usage : 0; }
        finally { HidD_FreePreparsedData(data); }
    }
    private static bool Contains(Field field,ushort usage) => field.MinimumUsage<=usage && field.MaximumUsage>=usage;
    private static bool? Charge(Field field,IntPtr data,byte[] bytes)
    {
        if(field.Page!=0x85 || !Contains(field,0x44)) return null;
        if(field.Button)
        {
            var usages=new ushort[128]; uint count=(uint)usages.Length;
            if(HidP_GetUsages(2,field.Page,field.Link,usages,ref count,data,bytes,(uint)bytes.Length)!=HidSuccess) return null;
            return usages.Take((int)count).Contains((ushort)0x44);
        }
        return HidP_GetUsageValue(2,field.Page,field.Link,0x44,out uint value,data,bytes,(uint)bytes.Length)==HidSuccess ? value!=0 : null;
    }
    internal static void ProbeEndpoint(HidDevice device,ReportDescriptor? descriptor,PnpDeviceState connection,List<string> log,Action<BatteryReading> add,Action save,string? receiverKind=null)
    {
        string endpoint=$"{device.VendorID:X4}:{device.ProductID:X4} path={device.DevicePath}";
        if(!connection.AllowsFreshHid) { log.Add($"HID probe {endpoint}: disconnected/not started; probing skipped."); return; }
        using var handle=CreateFileW(device.DevicePath,0,3,IntPtr.Zero,3,0,IntPtr.Zero);
        if(handle.IsInvalid) { log.Add($"HID probe {endpoint}: query handle denied, error={Marshal.GetLastWin32Error()}"); return; }
        if(!HidD_GetPreparsedData(handle,out IntPtr data)) { log.Add($"HID probe {endpoint}: no preparsed data."); return; }
        try
        {
            if(HidP_GetCaps(data,out var caps)!=HidSuccess) return;
            var fields=Fields(data,caps.FeatureValues,false); fields.AddRange(Fields(data,caps.FeatureButtons,true));
            uint top=((uint)caps.UsagePage<<16)|caps.Usage;
            string name; try { name=device.GetProductName(); } catch(IOException) { name="HID device"; }
            string? topKind=DeviceBatteryScanner.Classify(name,top) ?? receiverKind;
            log.Add($"HID probe {endpoint} usage={caps.UsagePage:X4}/{caps.Usage:X4} IsConnected={connection.IsConnected?.ToString() ?? "unknown"} Status={(connection.StatusOk ? "OK" : "not OK")} featureBytes={caps.FeatureLength} inputBytes={caps.InputLength}");
            var ids=fields.Select(f=>f.ReportId).Concat(descriptor?.FeatureReports.Select(r=>r.ReportID) ?? Array.Empty<byte>()).Distinct().OrderBy(i=>i).ToArray();
            if(ids.Length==0 && caps.FeatureLength>0) ids=new byte[]{0};
            int start=ids.Length==0 ? 0 : (int)((DateTimeOffset.UtcNow.ToUnixTimeSeconds()/15)%ids.Length);
            foreach(byte reportId in ids.Skip(start).Concat(ids.Take(start)).Take(4))
            {
                if(caps.FeatureLength==0 || caps.FeatureLength>1024) break;
                byte[] bytes=new byte[caps.FeatureLength]; bytes[0]=reportId;
                log.Add($"HID probe {endpoint} GetFeature id={reportId:X2} begin"); save();
                bool ok=HidD_GetFeature(handle,bytes,bytes.Length);
                log.Add($"HID probe {endpoint} GetFeature id={reportId:X2} success={ok} raw={(ok ? Convert.ToHexString(bytes.AsSpan(0,Math.Min(64,bytes.Length))) : "none")} bytes={bytes.Length} error={(ok ? 0 : Marshal.GetLastWin32Error())}"); save();
                if(!ok) continue;
                foreach(var field in fields.Where(f=>f.ReportId==reportId && !f.Button && ((f.Page==6 && Contains(f,0x20)) || (f.Page==0x85 && Contains(f,0x64)))))
                {
                    ushort usage=field.Page==6 ? (ushort)0x20 : (ushort)0x64;
                    if(HidP_GetUsageValue(2,field.Page,field.Link,usage,out uint raw,data,bytes,(uint)bytes.Length)!=HidSuccess || field.LogicalMax<=field.LogicalMin || raw>field.LogicalMax) continue;
                    int percentage=(int)Math.Round((raw-field.LogicalMin)*100d/(field.LogicalMax-field.LogicalMin));
                    string? kind=field.LinkPage==1 && field.LinkUsage==2 ? "Mouse" : field.LinkPage==1 && field.LinkUsage is 6 or 7 ? "Keyboard" : topKind;
                    bool charging=fields.Where(f=>f.ReportId==reportId && f.Link==field.Link).Any(f=>Charge(f,data,bytes)==true);
                    log.Add($"HID probe {endpoint} standard battery page={field.Page:X4} usage={usage:X4} raw={raw} percentage={percentage} owner={kind ?? "unknown"} charging={charging}");
                    if(kind!=null && percentage is >=1 and <=100) add(new(kind,name,percentage,charging,"HID native standard",device.DevicePath,true));
                }
            }
            if(caps.FeatureLength==0) log.Add($"HID probe {endpoint}: no GetFeature channel advertised.");
            // Only vendor-defined telemetry is read speculatively. Standard keyboard,
            // mouse and consumer-control input could contain user activity, not batteries.
            bool vendorInput=caps.UsagePage>=0xFF00 && caps.InputLength is >0 and <=1024 &&
                (descriptor==null || descriptor.InputReports.All(r=>r.GetAllUsages().All(u=>(u>>16)>=0xFF00)));
            if(vendorInput)
            {
                try
                {
                    if(device.TryOpen(out var opened))
                    {
                        using var stream=opened; stream.ReadTimeout=80; stream.WriteTimeout=80;
                        byte[] bytes=new byte[caps.InputLength]; int length=stream.Read(bytes);
                        log.Add($"HID probe {endpoint} vendor input raw={Convert.ToHexString(bytes.AsSpan(0,Math.Min(64,length)))} bytes={length}; unrecognized payload not interpreted as a percentage.");
                    }
                    else log.Add($"HID probe {endpoint}: vendor input interface denied.");
                }
                catch(Exception e) when(e is IOException or TimeoutException or UnauthorizedAccessException) { log.Add($"HID probe {endpoint}: vendor input {e.GetType().Name}"); }
            }
            else log.Add($"HID probe {endpoint}: ordinary input suppressed; feature/recognized battery reports only.");
        }
        finally { HidD_FreePreparsedData(data); save(); }
    }
}
