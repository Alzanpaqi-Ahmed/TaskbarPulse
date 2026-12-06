using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace TaskbarPulse;
internal static class SelfTests
{
    public static void Run()
    {
        var passed=new List<string>();
        void Check(bool condition,string name) { if (!condition) throw new InvalidOperationException(name); passed.Add(name); }
        DateTime now=new(2026,11,25,10,0,0,DateTimeKind.Utc);
        var schedule=new PrayerSchedule(); schedule.Ensure(now);
        Check(schedule.Entries.Count==15,"Three days of five prayers; no sunrise alarm");
        Check(schedule.Entries.Zip(schedule.Entries.Skip(1)).All(pair=>pair.First.Utc<pair.Second.Utc),"Prayer times strictly ordered");
        var today=schedule.Entries.Where(p=>TimeZoneInfo.ConvertTimeFromUtc(p.Utc,PrayerSchedule.Zone).Date==new DateTime(2026,11,25)).ToArray();
        Check((today[4].Utc-today[3].Utc)==TimeSpan.FromMinutes(90),"Umm al-Qura Isha interval");
        Check(today[0].Utc.Hour is >=1 and <=4 && today[3].Utc.Hour is >=14 and <=16,"KAUST UTC time sanity");
        var last=today[4]; Check(schedule.Next(last.Utc.AddSeconds(1)).Name=="Fajr","Midnight/after-Isha rollover");
        var ramadan=new DateTime(2026,3,5,10,0,0,DateTimeKind.Utc); schedule.Ensure(ramadan);
        var rd=schedule.Entries.Where(p=>TimeZoneInfo.ConvertTimeFromUtc(p.Utc,PrayerSchedule.Zone).Date==ramadan.Date).ToArray();
        Check(rd[4].Utc-rd[3].Utc==TimeSpan.FromMinutes(120),"Ramadan Isha interval");
        var eye=new EyeActivity(); bool reminded=false;
        for(int i=0;i<239;i++) reminded|=eye.Advance(TimeSpan.FromSeconds(5),TimeSpan.Zero,true);
        Check(!reminded,"No early eye reminder");
        Check(eye.Advance(TimeSpan.FromSeconds(5),TimeSpan.Zero,true),"Eye reminder at 20 active minutes");
        eye.Advance(TimeSpan.FromSeconds(5),TimeSpan.Zero,true);
        eye.Advance(TimeSpan.FromSeconds(5),TimeSpan.FromMinutes(3),true);
        Check(eye.Active==TimeSpan.FromSeconds(5),"Idle time does not advance eye timer");
        eye.Advance(TimeSpan.FromHours(2),TimeSpan.Zero,true);
        Check(eye.Active==TimeSpan.FromSeconds(5),"Suspend time excluded");
        eye.Advance(TimeSpan.FromSeconds(5),TimeSpan.Zero,false);
        Check(eye.Active==TimeSpan.Zero,"Disabled eye timer resets");
        var alarm=new PrayerAlarm(now); var prayer=new PrayerEntry("test",now.AddSeconds(5));
        Check(!alarm.Advance(now.AddSeconds(4),prayer),"No early adhan");
        Check(alarm.Advance(prayer.Utc,prayer),"Adhan at exact boundary");
        Check(!alarm.Advance(prayer.Utc.AddSeconds(1),prayer),"No duplicate adhan");
        alarm.Advance(now.AddSeconds(-10),prayer);
        Check(!alarm.Advance(prayer.Utc,prayer),"Clock rollback does not replay prayer");
        var resumed=new PrayerAlarm(now);
        Check(!resumed.Advance(now.AddHours(2),prayer),"No stale alarm on wake");
        string temp=Path.Combine(AppContext.BaseDirectory,"self-test-settings.json");
        try
        {
            var settings=new Settings { AdhanSound=false,ShowPrayer=false,EyeReminder=false,ShowEye=false,ShowBatteries=false };
            settings.Save(temp); var loaded=JsonSerializer.Deserialize<Settings>(File.ReadAllText(temp))!;
            Check(!loaded.AdhanSound && !loaded.ShowPrayer && !loaded.EyeReminder && !loaded.ShowEye && !loaded.ShowBatteries,"All independent settings round-trip");
        }
        finally { File.Delete(temp); }
        Check(File.Exists(Path.Combine(AppContext.BaseDirectory,"Assets","takbir.wav")),"WAV copied to output");
        Check(TaskbarPlacement.LeftOfTray(1600,200)==1392,"Exact eight-pixel tray gap");
        Check(TaskbarPlacement.LeftOfTray(1600,120)==1472,"Width changes keep right edge fixed");
        Check(TaskbarPlacement.LeftOfTray(-200,180)==-388,"Negative monitor coordinates supported");
        Check(PrayerSchedule.FormatCountdown("Dhuhr",200)=="Dhuhr - 3h 20m left","Prayer duration includes hours and minutes");
        Check(PrayerSchedule.FormatCountdown("Dhuhr",180)=="Dhuhr - 3h left","Prayer duration omits zero minutes");
        Check(PrayerSchedule.FormatCountdown("Dhuhr",60)=="Dhuhr - 1h left","Prayer duration at sixty minutes");
        Check(PrayerSchedule.FormatCountdown("Dhuhr",45)=="Dhuhr - 45m left","Prayer duration under one hour");
        Check(PrayerSchedule.FormatCountdown("Dhuhr",200,true)=="Dhuhr 3h 20m","Compact duration omits dash and left");
        Check(TaskbarPlacement.NeedsCompact(1600,200,1400),"Crowded app area requests compact mode");
        Check(!TaskbarPlacement.NeedsCompact(1600,200,1200),"Free app area keeps normal mode");
        Check(DeviceBatteryScanner.DecodeWindowsCharging(145)==(45,true),"Windows charging byte decoded");
        Check(DeviceBatteryScanner.DecodeWindowsCharging(200)==(100,true),"Windows charging at full capacity");
        Check(DeviceBatteryScanner.DecodeWindowsCharging(201)==(null,false),"Windows unknown sentinel is not a battery level");
        Check(DeviceBatteryScanner.DecodeWindowsCharging(null)==(null,false),"Missing charging property stays unknown");
        Check(DeviceBatteryScanner.Classify("Receiver",0x10006)=="Keyboard","Standard keyboard HID usage classified");
        Check(DeviceBatteryScanner.Classify("Receiver",0x10002)=="Mouse","Standard mouse HID usage classified");
        Check(HidBatteryScanner.DecodeLogitech(new byte[]{0x11,1,2,0x1A,15,1,1,0})==(15,true),"HID++ low charging battery decoded");
        Check(HidBatteryScanner.DecodeLogitech(new byte[]{0x11,1,2,0x1A,110,1,0,0})==(null,false),"HID++ invalid percentage rejected");
        var descriptor=new HidSharp.Reports.ReportDescriptor(new byte[]{
            0x05,0x01,0x09,0x06,0xA1,0x01,0x85,0x03,
            0x05,0x06,0x09,0x20,0x15,0x00,0x26,0xFF,0x00,0x75,0x08,0x95,0x01,0xB1,0x02,
            0x05,0x85,0x09,0x44,0x15,0x00,0x25,0x01,0x75,0x01,0x95,0x01,0xB1,0x02,
            0x75,0x07,0x95,0x01,0xB1,0x03,0xC0});
        var hidValue=HidBatteryScanner.DecodeStandardReport(descriptor.FeatureReports.Single(),new byte[]{3,128,1},new List<string>(),"test");
        Check(hidValue.Percentage==50 && hidValue.IsCharging==true,"Standard HID battery field scales and charging bit decodes");
        var buttons=new[]{
            new TaskbarPlacement.ButtonProbe("Appid:Excel","Taskbar.TaskListButton",true,false,900,960),
            new TaskbarPlacement.ButtonProbe("Appid:Word","Taskbar.TaskListButton",true,false,960,1020),
            new TaskbarPlacement.ButtonProbe("StartButton","Start",false,false,1700,1750),
            new TaskbarPlacement.ButtonProbe("SystemTray","TrayNotifyWnd",false,false,1800,1900),
            new TaskbarPlacement.ButtonProbe("Appid:Hidden","Taskbar.TaskListButton",true,true,2000,2100)};
        Check(TaskbarPlacement.Rightmost(buttons,0,1800)==1020,"Actual last app button ignores Start, tray, and offscreen apps");
        Check(TaskbarPlacement.FreeSpace(1800,1020)==764,"Free space preserves sixteen-pixel combined safety gap");
        Check(TaskbarPlacement.Excluded("StartButton","","Start") && TaskbarPlacement.Excluded("SearchButton","","") && TaskbarPlacement.Excluded("WidgetsButton","","") && TaskbarPlacement.Excluded("SystemTrayIcon","", ""),"Non-app taskbar controls excluded");
        Check(!TaskbarPlacement.NeedsCompact(1800,764,1020),"A layout equal to free space fits safely");
        Check(TaskbarPlacement.NeedsCompact(1800,765,1020),"One-pixel overflow triggers compact mode");
        Check(MainWindow.FormatPrayerRemaining(35)=="35m left","Two-line prayer countdown under an hour");
        Check(MainWindow.FormatPrayerRemaining(135)=="2h 15m left","Two-line prayer countdown hours and minutes");
        Check(MainWindow.FormatPrayerRemaining(120)=="2h left","Two-line prayer countdown omits zero minutes");
        Check(PnpBatteryScanner.AcceptCachedPercentage(40,false,true)==null,"Disconnected headset cached at 40 percent is rejected");
        Check(PnpBatteryScanner.AcceptCachedPercentage(40,null,true)==null,"Unknown connection state cannot show a cached battery");
        Check(PnpBatteryScanner.AcceptCachedPercentage(40,true,false)==null,"A non-OK devnode cannot show a cached battery");
        Check(PnpBatteryScanner.AcceptCachedPercentage(40,true,true)==40,"Connected OK devnode accepts a current battery");
        Check(PnpBatteryScanner.AcceptCachedPercentage(101,true,true)==null,"Invalid connected battery level is rejected");
        Check(PnpBatteryScanner.NormalizeId(@"\\?\hid#vid_03f0&pid_1a4a#endpoint#{00000000-0000-0000-0000-000000000000}#1")==@"HID\VID_03F0&PID_1A4A\ENDPOINT","HID endpoint IDs normalize for removal checks");
        Check(!new PnpDeviceState("HID\\X","",false,true,true,8,0).AllowsFreshHid,"An explicitly disconnected HID interface cannot restore a battery");
        Check(HpDongleScanner.IsCompositeReceiver(new uint[]{0x00010002,0x00010006,0xFF010004}),"Any vendor mouse keyboard vendor-page topology is composite");
        Check(HpDongleScanner.IsCompositeReceiver(new uint[]{0x00010002,0x00010006,0x000C0001}),"Consumer endpoint qualifies without a vendor whitelist");
        Check(!HpDongleScanner.IsCompositeReceiver(new uint[]{0x00010002,0xFF010004}),"A mouse-only receiver is not a mouse keyboard composite");
        Check(HpDongleScanner.ReceiverKey(@"USB\VID_9999&PID_1234\A",0x9999,0x1234,"one")!=HpDongleScanner.ReceiverKey(@"USB\VID_9999&PID_1234\B",0x9999,0x1234,"two"),"Identical VID PID receivers remain physically separate");
        Check(HpDongleScanner.ReceiverKey(@"USB\VID_9999&PID_1234\A",0x9999,0x1234,"mouse")==HpDongleScanner.ReceiverKey(@"USB\VID_9999&PID_1234\A",0x9999,0x1234,"keyboard"),"Sibling collections share their receiver group");
        Check(!PnpBatteryScanner.IsPhysicalUsbId(@"USB\VID_9999&PID_1234&MI_01\A") && PnpBatteryScanner.IsPhysicalUsbId(@"USB\VID_9999&PID_1234\A"),"Grouping walks past interface nodes to physical USB receiver");
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"self-test-results.json"),JsonSerializer.Serialize(passed,new JsonSerializerOptions{WriteIndented=true}));
    }
}
