using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace TaskbarPulse;
public sealed record BatteryReading(string Kind,string Name,int? Percentage,bool IsCharging=false,string Source="PnP",string DeviceId="",bool IsConnected=true)
{
    public int Percent => Percentage.GetValueOrDefault();
}
internal sealed record PnpDeviceState(string Id,string Name,bool? IsConnected,bool StatusOk,bool Present,uint Flags,uint Problem)
{
    public bool AllowsFreshHid => Present && StatusOk && IsConnected!=false && (IsConnected==true || !Id.Contains("BTH",StringComparison.OrdinalIgnoreCase));
}
internal sealed record WindowsBatterySnapshot(IReadOnlyList<BatteryReading> Readings,Dictionary<string,PnpDeviceState> Devices,List<string> Log);

internal static class PnpBatteryScanner
{
    [StructLayout(LayoutKind.Sequential)] private struct DeviceInfo { public int Size; public Guid Class; public uint Instance; public IntPtr Reserved; }
    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Format; public uint Id; public PropertyKey(string format,uint id) { Format=new Guid(format); Id=id; } }
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern IntPtr SetupDiGetClassDevs(IntPtr cls,string? enumerator,IntPtr parent,uint flags);
    [DllImport("setupapi.dll",SetLastError=true)] private static extern bool SetupDiEnumDeviceInfo(IntPtr set,uint index,ref DeviceInfo info);
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern bool SetupDiGetDevicePropertyW(IntPtr set,ref DeviceInfo info,ref PropertyKey key,out uint type,byte[] data,uint size,out uint required,uint flags);
    [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode)] private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set,ref DeviceInfo info,StringBuilder id,uint length,out uint required);
    [DllImport("cfgmgr32.dll")] private static extern uint CM_Get_DevNode_Status(out uint status,out uint problem,uint node,uint flags);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)] private static extern uint CM_Locate_DevNodeW(out uint node,string id,uint flags);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)] private static extern uint CM_Get_DevNode_PropertyW(uint node,ref PropertyKey key,out uint type,byte[] data,ref uint size,uint flags);
    private static PropertyKey Battery = new("104ea319-6ee2-4701-bd47-8ddbf425bbe5",2);
    private static PropertyKey Charging = new("49cd1f76-5626-4b17-a4e8-18b4aa1a2213",22);
    private static PropertyKey Connected = new("83da6326-97a6-4088-9453-a1923f573b29",15);
    private static PropertyKey Friendly = new("a45c254e-df1c-4efd-8020-67d146a850e0",14);
    private static PropertyKey Description = new("a45c254e-df1c-4efd-8020-67d146a850e0",2);
    private static readonly Guid MouseClass = new("4d36e96f-e325-11ce-bfc1-08002be10318");
    private static readonly Guid KeyboardClass = new("4d36e96b-e325-11ce-bfc1-08002be10318");
    internal static string NormalizeId(string id)
    {
        if(id.StartsWith(@"\\?\",StringComparison.Ordinal)) id=id.Substring(4);
        int guid=id.IndexOf("#{",StringComparison.Ordinal); if(guid>=0) id=id.Substring(0,guid);
        return id.Replace('#','\\').ToUpperInvariant();
    }
    [DllImport("cfgmgr32.dll")] private static extern uint CM_Get_Parent(out uint parent,uint node,uint flags);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)] private static extern uint CM_Get_Device_IDW(uint node,StringBuilder id,uint length,uint flags);
    internal static string? UsbParent(string path)
    {
        if(CM_Locate_DevNodeW(out uint node,NormalizeId(path),0)!=0) return null;
        for(int depth=0;depth<16;depth++)
        {
            var text=new StringBuilder(1024);
            if(CM_Get_Device_IDW(node,text,(uint)text.Capacity,0)==0 && IsPhysicalUsbId(text.ToString())) return text.ToString().ToUpperInvariant();
            if(CM_Get_Parent(out uint parent,node,0)!=0) break;
            node=parent;
        }
        return null;
    }
    internal static bool IsPhysicalUsbId(string id) => id.StartsWith(@"USB\VID_",StringComparison.OrdinalIgnoreCase) && !id.Contains("&MI_",StringComparison.OrdinalIgnoreCase);
    internal static int? AcceptCachedPercentage(int? percentage,bool? connected,bool statusOk) =>
        connected==true && statusOk && percentage is >=1 and <=100 ? percentage : null;
    private static bool StatusOk(uint result,uint flags,uint problem) => result==0 && problem==0 && (flags&0x400)==0 && (flags&8)!=0;
    internal static PnpDeviceState EndpointState(string path)
    {
        string id=NormalizeId(path);
        if(CM_Locate_DevNodeW(out uint node,id,0)!=0) return new(id,"",null,false,false,0,0);
        uint result=CM_Get_DevNode_Status(out uint status,out uint problem,node,0);
        byte[] data=new byte[1]; uint length=1;
        bool? connected=CM_Get_DevNode_PropertyW(node,ref Connected,out uint type,data,ref length,0)==0 && type==17 && length==1 ? data[0]!=0 : null;
        return new(id,"",connected,StatusOk(result,status,problem),true,status,problem);
    }
    public static WindowsBatterySnapshot ReadSnapshot()
    {
        var log=new List<string>(); var readings=new List<BatteryReading>();
        var states=new Dictionary<string,PnpDeviceState>(StringComparer.OrdinalIgnoreCase);
        IntPtr set=SetupDiGetClassDevs(IntPtr.Zero,null,IntPtr.Zero,6);
        if(set==new IntPtr(-1)) return new(readings,states,log);
        try
        {
            byte[] data=new byte[4096];
            for(uint index=0;;index++)
            {
                var info=new DeviceInfo { Size=Marshal.SizeOf<DeviceInfo>() };
                if(!SetupDiEnumDeviceInfo(set,index,ref info)) break;
                string name=ReadName(set,ref info,ref Friendly,data);
                if(name.Length==0) name=ReadName(set,ref info,ref Description,data);
                var instance=new StringBuilder(1024); SetupDiGetDeviceInstanceIdW(set,ref info,instance,(uint)instance.Capacity,out _);
                string id=NormalizeId(instance.ToString());
                bool? connected=SetupDiGetDevicePropertyW(set,ref info,ref Connected,out uint type,data,(uint)data.Length,out uint size,0) && type==17 && size==1 ? data[0]!=0 : null;
                uint result=CM_Get_DevNode_Status(out uint flags,out uint problem,info.Instance,0);
                bool ok=StatusOk(result,flags,problem);
                states[id]=new(id,name,connected,ok,true,flags,problem);
                int? rawBattery=ReadByte(set,ref info,ref Battery,data);
                int? rawCharging=ReadByte(set,ref info,ref Charging,data);
                var charging=DeviceBatteryScanner.DecodeWindowsCharging(rawCharging);
                int? cached=rawBattery is >=0 and <=100 ? rawBattery : charging.Percentage;
                int? accepted=AcceptCachedPercentage(cached,connected,ok);
                var vid=Regex.Match(id,@"(?i)VID[_&]([0-9A-F]{4})"); var pid=Regex.Match(id,@"(?i)PID[_&]([0-9A-F]{4})");
                log.Add($"PnP name={name} VID:PID={(vid.Success ? vid.Groups[1].Value : "n/a")}:{(pid.Success ? pid.Groups[1].Value : "n/a")} IsConnected={connected?.ToString() ?? "unknown"} Status={(ok ? "OK" : "not OK")} flags=0x{flags:X} problem={problem} cachedBattery={rawBattery?.ToString() ?? "null"} chargingRaw={rawCharging?.ToString() ?? "null"} accepted={accepted?.ToString() ?? "null"}");
                string? kind=info.Class==MouseClass ? "Mouse" : info.Class==KeyboardClass ? "Keyboard" : DeviceBatteryScanner.Classify(name);
                if(kind!=null) readings.Add(new(kind,name,accepted,accepted.HasValue && charging.IsCharging,"PnP",id,connected==true && ok));
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return new(readings,states,log);
    }
    private static int? ReadByte(IntPtr set,ref DeviceInfo info,ref PropertyKey key,byte[] data) =>
        SetupDiGetDevicePropertyW(set,ref info,ref key,out uint type,data,(uint)data.Length,out uint count,0) && type==3 && count==1 ? data[0] : null;
    private static string ReadName(IntPtr set,ref DeviceInfo info,ref PropertyKey key,byte[] data) =>
        SetupDiGetDevicePropertyW(set,ref info,ref key,out uint type,data,(uint)data.Length,out uint count,0) && type==18
            ? Encoding.Unicode.GetString(data,0,(int)count).TrimEnd('\0') : "";
}
public static partial class HpDongleScanner
{
    internal static string ReceiverKey(string? usbParent,int vid,int pid,string path) =>
        $"{vid:X4}:{pid:X4}|{usbParent ?? PnpBatteryScanner.NormalizeId(path)}";
    internal static bool IsCompositeReceiver(IEnumerable<uint> usages)
    {
        var values=new HashSet<uint>(usages);
        bool auxiliary=false;
        foreach(uint usage in values) if((usage>>16)>=0xFF00 || (usage>>16)==0x0C) auxiliary=true;
        return values.Contains(0x00010002) && values.Contains(0x00010006) && auxiliary;
    }
    public static IReadOnlyList<BatteryReading> Scan() => DeviceBatteryScanner.Scan();
}
