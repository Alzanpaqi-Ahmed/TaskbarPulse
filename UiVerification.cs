using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TaskbarPulse;
public partial class MainWindow
{
    private async Task MeasurePerformance()
    {
        await Task.Delay(5000);
        using var process=Process.GetCurrentProcess();
        double initialWorkingSet=Math.Round(process.WorkingSet64/1048576d,2);
        var cpu=process.TotalProcessorTime; var clock=Stopwatch.StartNew();
        await Task.Delay(30000); process.Refresh();
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"performance.json"),JsonSerializer.Serialize(new {
            StartupTrimSucceeded=_startupTrimSucceeded,WorkingSetLimitSucceeded=_workingSetLimitSucceeded,WorkingSetLimitMB=24,WorkingSetAfterWarmupMB=initialWorkingSet,
            WorkingSetMB=Math.Round(process.WorkingSet64/1048576d,2),PrivateMB=Math.Round(process.PrivateMemorySize64/1048576d,2),
            IdleCpuPercent=Math.Round((process.TotalProcessorTime-cpu).TotalSeconds/clock.Elapsed.TotalSeconds/Environment.ProcessorCount*100,4),
            LogicalProcessors=Environment.ProcessorCount,Under25MB=process.WorkingSet64<25*1048576,SampleSeconds=clock.Elapsed.TotalSeconds
        },new JsonSerializerOptions{WriteIndented=true}));
        Close();
    }
    private void SavePrayerPreview(string filename)
    {
        UpdateLayout();
        var image=new RenderTargetBitmap((int)Math.Ceiling(ActualWidth*3),(int)Math.Ceiling(ActualHeight*3),288,288,PixelFormats.Pbgra32);
        image.Render(RootBorder); var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(image));
        using(var file=File.Create(Path.Combine(AppContext.BaseDirectory,filename))) png.Save(file);
    }
    // Opt-in integration verification. No saved preferences are changed, no audio is played.
    private async Task VerifyUi()
    {
        var checks=new List<string>();
        void Check(bool condition,string name) { if (!condition) throw new InvalidOperationException(name); checks.Add(name); File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"ui-verification-progress.json"),JsonSerializer.Serialize(checks)); }
        try
        {
            await Task.Delay(1500);
            Check(_sound.IsLoadCompleted && _audioError==null,"WAV loads successfully with SoundPlayer");
            Check(IsVisible && ActualWidth>100 && ActualHeight==48,"Overlay visible with compact layout");
            Check(Native.IsWindowVisible(_hwnd) && Opacity==1,"Native overlay is visible on the desktop");
            Check(PrayerNameText.Text==_prayerName && PrayerRemainingText.Text==FormatPrayerRemaining(_remainingMinutes) && PrayerNameText.FlowDirection==FlowDirection.LeftToRight,"English left-to-right prayer countdown");
            Check((string)SoundOption.Header=="Adhan Sound (Takbir)" && (string)PrayerOption.Header=="Show Prayer Times" && (string)ReminderOption.Header=="Eye Rest Reminder" && (string)EyeOption.Header=="Show Eye Icon" && (string)BatteryOption.Header=="Show Battery Indicators","English settings labels");
            SetBatteryTile(null,MouseGauge,MousePercent,MouseTile); UpdateSectionVisibility(); UpdateLayout();
            double withoutMouse=ActualWidth;
            SetBatteryTile(new("Mouse","Verification mouse",100),MouseGauge,MousePercent,MouseTile); UpdateSectionVisibility(); UpdateLayout();
            Check(MouseTile.Visibility==Visibility.Visible && MousePercent.Text=="100%" && ActualWidth>withoutMouse,"Valid battery appears and expands strip");
            Check(!MouseGauge.UsesAlertColor,"Battery above 20 percent is green");
            SetBatteryTile(new("Mouse","Verification mouse",20),MouseGauge,MousePercent,MouseTile);
            Check(MouseGauge.UsesAlertColor,"Battery at 20 percent is red");
            SetBatteryTile(new("Mouse","Verification mouse",21),MouseGauge,MousePercent,MouseTile);
            Check(!MouseGauge.UsesAlertColor,"Battery at 21 percent returns green");
            SetBatteryTile(new("Mouse","Charging mouse",15,true),MouseGauge,MousePercent,MouseTile);
            Check(MouseGauge.IsCharging && !MouseGauge.UsesAlertColor && MousePercent.Text.Contains("⚡"),"Low charging battery remains green and displays lightning bolt");
            SetBatteryTile(new("Mouse","Wired mouse",null),MouseGauge,MousePercent,MouseTile);
            Check(MouseTile.Visibility==Visibility.Collapsed && MousePercent.Text=="","Wired or batteryless mouse is hidden");
            SetBatteryTile(new("Headset","Disconnected cached headset",40,DeviceId:"test",IsConnected:false),HeadsetGauge,HeadsetPercent,HeadsetTile);
            Check(HeadsetTile.Visibility==Visibility.Collapsed && HeadsetPercent.Text=="","Disconnected cached headset disappears even with 40 percent present");
            SetCompact(true);
            Check(RootBorder.Padding.Left==4 && EyeAnchor.Width==28 && PrayerRemainingText.Text.EndsWith(" left"),"Compact mode uses four-pixel padding, compact eye hit area and two-line prayer text");
            RefreshLayoutAndPosition();
            foreach(int invalid in new[]{0,-1,101})
            {
                SetBatteryTile(new("Mouse","Verification mouse",invalid),MouseGauge,MousePercent,MouseTile);
                Check(MouseTile.Visibility==Visibility.Collapsed && MousePercent.Text=="","Invalid battery is collapsed: "+invalid);
            }
            await ScanBatteries(); UpdateLayout(); PositionAtTaskbar();
            var taskbar=Native.FindWindow("Shell_TrayWnd",null);
            var tray=Native.FindWindowEx(taskbar,IntPtr.Zero,"TrayNotifyWnd",null);
            Check(tray!=IntPtr.Zero && Native.GetWindowRect(tray,out _),"Native system tray located");
            Native.GetWindowRect(tray,out var trayBounds); Native.GetWindowRect(_hwnd,out var windowBounds);
            Check(trayBounds.Left-windowBounds.Right==8,"Live window exactly eight physical pixels left of tray");
            Check(RootBorder.Background is SolidColorBrush pill && pill.Color==Color.FromArgb(0xF2,0x1F,0x1F,0x1F) && RootBorder.CornerRadius.TopLeft==6,"Dark taskbar-matched pill background and corners");
            using(var placement=JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"taskbar-placement.json"))))
            {
                var info=placement.RootElement;
                if(info.GetProperty("FitsInTaskbar").GetBoolean())
                {
                    Check(info.GetProperty("Width").GetInt32()<=info.GetProperty("FreeSpace").GetInt32(),"Docked pill fits strictly within confirmed free space");
                    Check(info.GetProperty("Left").GetInt32()>=info.GetProperty("Snapshot").GetProperty("RightmostAppRight").GetInt32()+8,"Docked pill clears actual last app button");
                }
                else
                {
                    Native.GetWindowRect(taskbar,out var taskbarRect);
                    Check(windowBounds.Bottom<=taskbarRect.Top,"Insufficient or unknown space uses non-overlapping fallback");
                }
            }
            Check(PrayerIndicator.Width==28 && PrayerGauge.Width==28 && PrayerGauge.Height==28 && PrayerGauge.StrokeThickness==3,"Prayer ring is 28px with a 3px stroke");
            Check(PrayerNameText.FontSize==11.5 && PrayerNameText.FontWeight==FontWeights.SemiBold && PrayerNameText.LineHeight==13 && PrayerRemainingText.FontSize==9.5 && PrayerRemainingText.LineHeight==11,"Prayer labels use the exact two-line typography");
            Check(((SolidColorBrush)PrayerNameText.Foreground).Color==Color.FromRgb(0xF5,0xF5,0xF7) && ((SolidColorBrush)PrayerRemainingText.Foreground).Color==Color.FromRgb(0xCB,0xD5,0xE1),"Prayer label colors are white and soft gray");
            Check(((SolidColorBrush)PrayerGauge.ProgressBrush).Color==Color.FromRgb(0,0xD4,0xFF) && ((SolidColorBrush)PrayerGauge.TrackBrush).Color==Color.FromRgb(0x33,0x41,0x55),"Prayer ring uses cyan and dark slate");
            Check(((SolidColorBrush)PrayerIcon.Fill).Color==Colors.White && PrayerIcon.Data!=null && PrayerLabels.Margin.Left==6,"White mosque silhouette and six-pixel label gap");
            SetPulse(false); SavePrayerPreview("prayer-normal.png");
            int previewMinutes=_remainingMinutes; double previewProgress=PrayerGauge.Value;
            _prayerTimer.Stop(); _remainingMinutes=3; PrayerGauge.Value=0.98; UpdatePrayerLabels();
            SetPulse(true); await Task.Delay(150);
            Check(PrayerGauge.IsAlert && PrayerGauge.Effect==PrayerGlow && PrayerGlow.Color==Color.FromRgb(0xEF,0x44,0x44) && PrayerGlow.BlurRadius==8 && PrayerGlow.ShadowDepth==0 && PrayerIndicator.HasAnimatedProperties,"Red pre-adhan glow and breathing pulse start");
            SavePrayerPreview("prayer-alert.png");
            SetPulse(false); _remainingMinutes=previewMinutes; PrayerGauge.Value=previewProgress; UpdatePrayerLabels(); UpdatePrayer();
            Check(!PrayerGauge.IsAlert && PrayerGauge.Effect==null && !PrayerIndicator.HasAnimatedProperties && PrayerIndicator.Opacity==1,"Adhan boundary clears glow and pulse and restores cyan");
            int oldGeneration=_batteryGeneration; bool messageHandled=false;
            WindowMessage(_hwnd,0x0219,new IntPtr(0x0007),IntPtr.Zero,ref messageHandled);
            Check(_batteryGeneration==oldGeneration+1 && _deviceRefreshTimer.IsEnabled && _deviceRefreshTimer.Interval==TimeSpan.FromMilliseconds(250),"WM_DEVICECHANGE queues a coalesced connection refresh");
            Check(_batteryTimer.Interval==TimeSpan.FromSeconds(15),"Fallback battery polling is fifteen seconds");
            _deviceRefreshTimer.Stop(); _rescanPending=false;
            if(Array.IndexOf(Environment.GetCommandLineArgs(),"--layout-only")>=0)
            {
                var preview=new RenderTargetBitmap((int)Math.Ceiling(ActualWidth*2),(int)Math.Ceiling(ActualHeight*2),192,192,PixelFormats.Pbgra32);
                preview.Render(RootBorder); var png=new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(preview));
                using(var file=File.Create(Path.Combine(AppContext.BaseDirectory,"toolbar-preview.png"))) png.Save(file);
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"ui-verification.json"),JsonSerializer.Serialize(new { Checks=checks,LayoutOnly=true },new JsonSerializerOptions { WriteIndented=true }));
                return;
            }
            double initial=ActualWidth;
            _settings.ShowPrayer=false; ApplySettings();
            Check(ActualWidth<initial && Divider.Visibility==Visibility.Collapsed,"Hiding prayer collapses section and divider");
            _settings.ShowPrayer=true; ApplySettings();
            OpenTrayMenu(); Check(QuickMenu.IsOpen && SoundOption.IsCheckable && BatteryOption.IsCheckable,"Shared tray context menu opens with checkable settings");
            QuickMenu.IsOpen=false;
            ShowEyePopup(); Check(EyePopup.IsOpen,"Eye popup opens");
            await Task.Delay(700);
            PopupEnter(PopupBody,new MouseEventArgs(Mouse.PrimaryDevice,0));
            var remaining=_popupRemaining;
            await Task.Delay(5200);
            Check(EyePopup.IsOpen && _popupRemaining==remaining,"Hover pauses five-second dismissal");
            PopupLeave(PopupBody,new MouseEventArgs(Mouse.PrimaryDevice,0));
            await Task.Delay(5000);
            Check(!EyePopup.IsOpen,"Dismissal resumes after mouse leave");
            ShowEyePopup(); FadePopup(TimeSpan.FromMilliseconds(150),true);
            await Task.Delay(250);
            Check(!EyePopup.IsOpen,"Click dismissal completes in 150ms");
            _settings.ShowEye=false; ApplySettings(); ShowEyePopup();
            Check(EyePopup.IsOpen && EyePopup.PlacementTarget==null,"Hidden eye icon does not disable reminders");
            EyePopup.IsOpen=false; _popupTimer.Stop(); _settings.ShowEye=true; ApplySettings();
            ShowEyePopup(); _settings.EyeReminder=false; ApplySettings();
            Check(!EyePopup.IsOpen,"Disabling reminders dismisses popup");
            _settings.EyeReminder=true; ApplySettings();
            SetPulse(true); Check(PrayerIndicator.HasAnimatedProperties && PrayerGauge.IsAlert && PrayerGauge.Effect==PrayerGlow,"Prayer ring glows red and indicator pulses");
            SetPulse(false); Check(!PrayerIndicator.HasAnimatedProperties && PrayerIndicator.Opacity==1 && !PrayerGauge.IsAlert && PrayerGauge.Effect==null,"Prayer ring returns cyan without glow after alert");
            StartEyeRest(); Check(_eyeResting && EyeIcon.Stroke==Gauge.Red,"Eye rest starts red with popup");
            await Task.Delay(19500);
            Check(_eyeResting && EyeIcon.Stroke==Gauge.Red,"Eye remains red for the full rest duration");
            await Task.Delay(900);
            Check(!_eyeResting && EyeIcon.Stroke==Gauge.Green && _activity.Active<TimeSpan.FromSeconds(5),"Eye returns green and activity timer resets after 20 seconds");
            var image=new RenderTargetBitmap((int)Math.Ceiling(ActualWidth*2),(int)Math.Ceiling(ActualHeight*2),192,192,PixelFormats.Pbgra32);
            image.Render(RootBorder);
            var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
            using(var file=File.Create(Path.Combine(AppContext.BaseDirectory,"toolbar-preview.png"))) encoder.Save(file);
            using var process=Process.GetCurrentProcess();
            TimeSpan startCpu=process.TotalProcessorTime; var clock=Stopwatch.StartNew();
            await Task.Delay(15000); process.Refresh();
            var report=new { Checks=checks,WorkingSetMB=Math.Round(process.WorkingSet64/1048576d,2),PrivateMB=Math.Round(process.PrivateMemorySize64/1048576d,2),IdleCpuPercent=Math.Round((process.TotalProcessorTime-startCpu).TotalSeconds/clock.Elapsed.TotalSeconds/Environment.ProcessorCount*100,4),LogicalProcessors=Environment.ProcessorCount,Under25MB=process.WorkingSet64<25*1048576,Width=ActualWidth,Height=ActualHeight,TaskbarBounds= new {Left,Top} };
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"ui-verification.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
        }
        catch(Exception ex) { File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"ui-verification-error.txt"),ex.ToString()); }
        finally { Close(); }
    }
}
