using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Media;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace TaskbarPulse;
public partial class MainWindow : Window
{
    private readonly Settings _settings = Settings.Load();
    private readonly PrayerSchedule _schedule = new();
    private readonly PrayerAlarm _alarm = new(DateTime.UtcNow);
    private readonly EyeActivity _activity = new();
    private readonly Stopwatch _activityClock = Stopwatch.StartNew();
    private readonly DispatcherTimer _activityTimer = new(DispatcherPriority.Background) { Interval=TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer _batteryTimer = new(DispatcherPriority.Background) { Interval=TimeSpan.FromSeconds(15) };
    private readonly DispatcherTimer _deviceRefreshTimer=new(DispatcherPriority.Normal) { Interval=TimeSpan.FromMilliseconds(250) };
    private readonly Dictionary<string,BatteryReading> _displayedBatteries=new();
    private IntPtr _deviceNotifications;
    private int _batteryGeneration;
    private bool _rescanPending,_connectionChecking,_connectionRescanPending;
    private readonly DispatcherTimer _prayerTimer = new(DispatcherPriority.Normal);
    private readonly DispatcherTimer _popupTimer = new(DispatcherPriority.Normal);
    private readonly DispatcherTimer _eyeRestTimer = new(DispatcherPriority.Normal);
    private long _eyeRestStarted;
    private bool _eyeResting;
    private readonly TrayIcon _tray;
    private readonly SoundPlayer _sound = new(Path.Combine(AppContext.BaseDirectory,"Assets","takbir.wav"));
    private HwndSource? _source;
    private IntPtr _hwnd;
    private bool _closed, _scanning, _pulsing, _fading, _popupHovered;
    private long _popupStart;
    private TimeSpan _popupRemaining;
    private string? _audioError;
    private readonly bool _verification;
    private readonly bool _measure;
    private (int X,int Y,int W,int H) _lastPosition;
    private bool _startupTrimSucceeded;
    private bool _workingSetLimitSucceeded;
    private bool _compact,_positioning;
    private int _normalWidth;
    private readonly TaskbarPlacement.AppButtonMonitor _appButtons=new();
    private readonly DispatcherTimer _placementTimer=new(DispatcherPriority.Normal) { Interval=TimeSpan.FromMilliseconds(100) };
    private string _placementStatus="";
    private int _placementQueued;
    private Native.TaskbarChangeEvents? _taskbarEvents;
    private static readonly DropShadowEffect PrayerGlow=CreatePrayerGlow();
    private static DropShadowEffect CreatePrayerGlow()
    {
        var glow=new DropShadowEffect { Color=Color.FromRgb(0xEF,0x44,0x44),BlurRadius=8,ShadowDepth=0,Opacity=0.8 };
        glow.Freeze(); return glow;
    }
    private string _prayerName="";
    private int _remainingMinutes;

    public MainWindow(bool verification=false,bool measure=false)
    {
        _verification=verification;
        _measure=measure;
        InitializeComponent();
        RootBorder.ContextMenu=QuickMenu;
        _appButtons.Changed+=TaskbarButtonsChanged;
        _placementTimer.Tick+=(_,_)=> { _placementTimer.Stop(); System.Threading.Interlocked.Exchange(ref _placementQueued,0); PositionAtTaskbar(); };
        if (verification) ShowInTaskbar=true;
        _tray = new TrayIcon();
        _sound.LoadCompleted += SoundLoaded;
        try { _sound.LoadAsync(); } catch (Exception e) when (e is IOException or InvalidOperationException) { _audioError=e.Message; }
        SourceInitialized += OnSourceInitialized;
        Loaded += async (_,_) =>
        {
            TraceVerification("Loaded");
            ApplySettings(); UpdatePrayer(); PositionAtTaskbar(); _activityTimer.Start(); _batteryTimer.Start();
            await ScanBatteries(); TraceVerification("Battery scan complete"); await Task.Delay(2000);
            if (_closed) return;
            _startupTrimSucceeded=Native.TrimStartupWorkingSet();
            _workingSetLimitSucceeded=Native.LimitWorkingSet();
            TraceVerification("Startup trim and cap complete");
            if (_verification) await VerifyUi(); else if (_measure) await MeasurePerformance();
        };
        SizeChanged += (_,_) => { if (_hwnd!=IntPtr.Zero) PositionAtTaskbar(); };
        _activityTimer.Tick += ActivityTick;
        _batteryTimer.Tick += async (_,_) => await ScanBatteries();
        _deviceRefreshTimer.Tick+=async (_,_)=>
        {
            _deviceRefreshTimer.Stop();
            await RefreshConnectionsOnly();
            if(_closed) return;
            if(_scanning) { _rescanPending=true; return; }
            _rescanPending=false; await ScanBatteries();
        };
        _prayerTimer.Tick += (_,_) => UpdatePrayer();
        _popupTimer.Tick += (_,_) => FadePopup(TimeSpan.FromMilliseconds(350));
        _eyeRestTimer.Tick += (_,_) => FinishEyeRest();
    }
    private void TraceVerification(string stage)
    {
        if(_verification) File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"verification-stage.txt"),stage);
    }
    private void OnSourceInitialized(object? sender,EventArgs e)
    {
        _hwnd=new WindowInteropHelper(this).Handle;
        if (!_verification) Native.SetToolWindow(_hwnd);
        _source=HwndSource.FromHwnd(_hwnd); _source?.AddHook(WindowMessage);
        _tray.Attach(_hwnd);
        _deviceNotifications=Native.RegisterHardwareNotifications(_hwnd);
        _taskbarEvents=new Native.TaskbarChangeEvents(_appButtons.Invalidate);
    }
    private IntPtr WindowMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if(message==0x0219 && wParam.ToInt64() is 0x0007 or 0x8000 or 0x8003 or 0x8004 or 0x8006 or 0x0018)
        { QueueDeviceRefresh(); }
        if (message==TrayIcon.CallbackMessage && lParam.ToInt32() is 0x205 or 0x7B)
        { OpenTrayMenu(); handled=true; return IntPtr.Zero; }
        if (message==0x21) { handled=true; return new IntPtr(3); } // MA_NOACTIVATE
        if (message==0x84)
        {
            long packed=lParam.ToInt64();
            var point=RootBorder.PointFromScreen(new Point(unchecked((short)(packed&0xffff)),unchecked((short)((packed>>16)&0xffff))));
            // Transparent gaps have no WPF visual hit. Visible tiles remain interactive.
            if (RootBorder.InputHitTest(point)==null) { handled=true; return new IntPtr(-1); }
        }
        if (message is 0x7E or 0x2E0 or 0x1A) Dispatcher.BeginInvoke(new Action(PositionAtTaskbar));
        return IntPtr.Zero;
    }
    private void PositionAtTaskbar()
    {
        if (_hwnd==IntPtr.Zero || _closed || _positioning) return;
        _positioning=true;
        try
        {
        var taskbar=Native.FindWindow("Shell_TrayWnd",null);
        if (taskbar==IntPtr.Zero || !Native.GetWindowRect(taskbar,out var rect)) { Opacity=0; return; }
        // Win11 bottom taskbar; do not expand into the desktop when auto-hide retracts it.
        var screen=Native.ScreenBounds(taskbar);
        bool visible=Native.IsWindowVisible(taskbar) && rect.Top < screen.Bottom-3 && rect.Bottom-rect.Top>=24;
        if (!visible || Strip.Children.OfType<FrameworkElement>().Where(c => c is not Popup).All(c=>c.Visibility!=Visibility.Visible))
        { Opacity=0; return; }
        Opacity=1;
        double scale=VisualTreeHelper.GetDpi(this).DpiScaleX;
        int width=(int)Math.Ceiling(ActualWidth*scale),height=(int)Math.Ceiling(ActualHeight*scale);
        if(!_compact || _normalWidth==0) _normalWidth=width;
        var tray=Native.FindWindowEx(taskbar,IntPtr.Zero,"TrayNotifyWnd",null);
        // The system tray width varies with DPI, language and notification icons.
        if (tray==IntPtr.Zero || !Native.GetWindowRect(tray,out var trayRect)) { Opacity=0; return; }
        _appButtons.Request(taskbar,rect.Left,rect.Top,rect.Bottom,trayRect.Left);
        var snapshot=_appButtons.Current;
        bool known=snapshot?.Known==true;
        bool compact=!known || _normalWidth>snapshot!.FreeSpace;
        SetCompact(compact); UpdateLayout();
        width=(int)Math.Ceiling(ActualWidth*scale);
        int x=TaskbarPlacement.LeftOfTray(trayRect.Left,width);
        int y=rect.Top+Math.Max(0,(rect.Bottom-rect.Top-height)/2);
        bool fits=known && width<=snapshot!.FreeSpace;
        if(!fits) y=rect.Top-height-4;
        string status=$"{known}:{snapshot?.AppCount}:{snapshot?.RightmostAppRight}:{trayRect.Left}:{width}:{compact}:{fits}:{x}:{y}";
        if(status!=_placementStatus)
        {
            _placementStatus=status;
            try
            {
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"taskbar-placement.json"),System.Text.Json.JsonSerializer.Serialize(new {
                    Known=known,Snapshot=snapshot,FreeSpace=snapshot?.FreeSpace,Compact=compact,FitsInTaskbar=fits,
                    Mode=fits ? (compact ? "Compact" : "Normal") : "AboveTaskbar",Left=x,Top=y,Width=width,Height=height,TrayGap=8
                },new System.Text.Json.JsonSerializerOptions { WriteIndented=true }));
            }
            catch(IOException) { } catch(UnauthorizedAccessException) { }
        }
        var position=(x,y,width,height);
        if (_lastPosition!=position) { Native.SetWindowPos(_hwnd,new IntPtr(-1),x,y,width,height,0x10); _lastPosition=position; }
        }
        finally { _positioning=false; }
    }
    private void TaskbarButtonsChanged()
    {
        if(_closed || Dispatcher.HasShutdownStarted) return;
        if(System.Threading.Interlocked.CompareExchange(ref _placementQueued,1,0)!=0) return;
        Dispatcher.BeginInvoke(new Action(()=> { if(!_closed && !_placementTimer.IsEnabled) _placementTimer.Start(); }));
    }
    private void SetCompact(bool compact)
    {
        _compact=compact;
        RootBorder.Padding=new Thickness(compact ? 4 : 6,2,compact ? 4 : 6,2);
        foreach(var tile in new[]{MouseTile,KeyboardTile,HeadsetTile}) tile.Width=compact ? 34 : 38;
        EyeAnchor.Width=compact ? 28 : 32;
        Divider.Margin=new Thickness(compact ? 4 : 6,0,compact ? 4 : 6,0);
        UpdatePrayerLabels();
    }
    private void RefreshLayoutAndPosition()
    {
        SetCompact(false); _normalWidth=0; UpdateLayout(); PositionAtTaskbar();
    }
    private void QueueDeviceRefresh()
    {
        if(_closed) return;
        _batteryGeneration++; _rescanPending=true;
        if(_connectionChecking) _connectionRescanPending=true;
        if(!_settings.ShowBatteries) return;
        _deviceRefreshTimer.Stop(); _deviceRefreshTimer.Start();
    }
    private void UpdateBatteryRow(string kind,BatteryReading? reading)
    {
        if(reading?.IsConnected==true && reading.Percentage is >=1 and <=100) _displayedBatteries[kind]=reading;
        else _displayedBatteries.Remove(kind);
        switch(kind)
        {
            case "Mouse": SetBatteryTile(reading,MouseGauge,MousePercent,MouseTile); break;
            case "Keyboard": SetBatteryTile(reading,KeyboardGauge,KeyboardPercent,KeyboardTile); break;
            case "Headset": SetBatteryTile(reading,HeadsetGauge,HeadsetPercent,HeadsetTile); break;
        }
    }
    private void ApplyWindowsConnections(WindowsBatterySnapshot snapshot)
    {
        foreach(string kind in new[]{"Mouse","Keyboard","Headset"})
        {
            if(_displayedBatteries.TryGetValue(kind,out var last) && last.Source.StartsWith("HID",StringComparison.Ordinal) && DeviceBatteryScanner.EndpointConnected(last.DeviceId,snapshot)) continue;
            var reading=snapshot.Readings.FirstOrDefault(r=>r.Kind==kind && r.IsConnected && r.Percentage is >=1 and <=100);
            UpdateBatteryRow(kind,reading);
        }
        UpdateSectionVisibility(); RefreshLayoutAndPosition();
    }
    private async Task RefreshConnectionsOnly()
    {
        if(_closed || !_settings.ShowBatteries) return;
        if(_connectionChecking) { _connectionRescanPending=true; return; }
        _connectionChecking=true; int generation=_batteryGeneration;
        try
        {
            var snapshot=await Task.Run(()=> { var snapshot=PnpBatteryScanner.ReadSnapshot(); DeviceBatteryScanner.WriteDiagnostics(snapshot); return snapshot; });
            if(!_closed && generation==_batteryGeneration) ApplyWindowsConnections(snapshot);
        }
        finally
        {
            _connectionChecking=false;
            if(_connectionRescanPending && !_closed) { _connectionRescanPending=false; _deviceRefreshTimer.Stop(); _deviceRefreshTimer.Start(); }
        }
    }
    private async Task ScanBatteries()
    {
        if(_scanning || !_settings.ShowBatteries || _closed) return;
        _scanning=true; int generation=_batteryGeneration;
        try
        {
            var readings=await Task.Run(()=>DeviceBatteryScanner.Scan(snapshot=>
            {
                if(_closed || Dispatcher.HasShutdownStarted) return;
                Dispatcher.BeginInvoke(new Action(()=> { if(!_closed && generation==_batteryGeneration) ApplyWindowsConnections(snapshot); }));
            }));
            if(_closed) return;
            if(generation!=_batteryGeneration) { _rescanPending=true; return; }
            foreach(string kind in new[]{"Mouse","Keyboard","Headset"})
                UpdateBatteryRow(kind,readings.FirstOrDefault(r=>r.Kind==kind && r.IsConnected && r.Percentage is >=1 and <=100));
            UpdateSectionVisibility(); RefreshLayoutAndPosition();
        }
        catch(Exception e) when(e is System.Runtime.InteropServices.ExternalException or Win32Exception) { BatterySection.ToolTip=e.Message; }
        finally
        {
            _scanning=false;
            if(_rescanPending && !_closed && _settings.ShowBatteries) { _deviceRefreshTimer.Stop(); _deviceRefreshTimer.Start(); }
        }
    }
    private static void SetBatteryTile(BatteryReading? item,Gauge gauge,TextBlock label,FrameworkElement tile)
    {
        bool valid=item?.IsConnected==true && item.Percentage is >=1 and <=100;
        tile.Visibility=valid ? Visibility.Visible : Visibility.Collapsed;
        gauge.Value=valid ? item!.Percent/100d : 0;
        gauge.IsCharging=valid && item!.IsCharging;
        label.Text=valid ? item!.Percent+"%"+(item.IsCharging ? " ⚡" : "") : "";
        tile.ToolTip=valid ? item!.Name+" — "+item.Percent+"%"+(item.IsCharging ? " (charging)" : "")+" — "+item.Source : null;
    }
    private void UpdateSectionVisibility()
    {
        bool batteries=_settings.ShowBatteries && (MouseTile.Visibility==Visibility.Visible || KeyboardTile.Visibility==Visibility.Visible || HeadsetTile.Visibility==Visibility.Visible);
        BatterySection.Visibility=batteries ? Visibility.Visible : Visibility.Collapsed;
        Divider.Visibility=_settings.ShowPrayer && (_settings.ShowEye || batteries) ? Visibility.Visible : Visibility.Collapsed;
    }
    private void ActivityTick(object? sender,EventArgs e)
    {
        TimeSpan elapsed=_activityClock.Elapsed; _activityClock.Restart();
        if (!_eyeResting && _activity.Advance(elapsed,Native.IdleTime(),_settings.EyeReminder)) StartEyeRest();
        PositionAtTaskbar();
    }
    private void UpdatePrayer()
    {
        _prayerTimer.Stop();
        DateTime now=DateTime.UtcNow;
        var previous=_schedule.Previous(now);
        if (_alarm.Advance(now,previous)) { SetPulse(false); if (_settings.AdhanSound) PlayAdhan(false); }
        var next=_schedule.Next(now);
        TimeSpan remaining=next.Utc-now;
        int minutes=(int)Math.Ceiling(remaining.TotalMinutes);
        _prayerName=next.Name; _remainingMinutes=minutes;
        UpdatePrayerLabels();
        PrayerGauge.Value=Math.Clamp((now-previous.Utc).TotalSeconds/(next.Utc-previous.Utc).TotalSeconds,0,1);
        SetPulse(_settings.ShowPrayer && remaining.TotalMinutes<=3 && remaining>TimeSpan.Zero);
        // Wake at the next displayed-minute boundary, warning boundary, or exact adhan deadline.
        double seconds=Math.Min(60,remaining.TotalSeconds);
        double boundary=remaining.TotalSeconds-(minutes-1)*60d;
        seconds=Math.Min(seconds,Math.Max(0.05,boundary));
        _prayerTimer.Interval=TimeSpan.FromSeconds(Math.Max(0.05,seconds));
        _prayerTimer.Start();
        RefreshLayoutAndPosition();
    }
    internal static string FormatPrayerRemaining(int minutes)
    {
        minutes=Math.Max(0,minutes);
        string duration=minutes<60 ? $"{minutes}m" : minutes%60==0 ? $"{minutes/60}h" : $"{minutes/60}h {minutes%60}m";
        return duration+" left";
    }
    private void UpdatePrayerLabels()
    {
        if(PrayerNameText.Text!=_prayerName) PrayerNameText.Text=_prayerName;
        string remaining=FormatPrayerRemaining(_remainingMinutes);
        if(PrayerRemainingText.Text!=remaining) PrayerRemainingText.Text=remaining;
    }
    private void SetPulse(bool enable)
    {
        PrayerGauge.IsAlert=enable;
        PrayerGauge.Effect=enable ? PrayerGlow : null;
        if (_pulsing==enable) return;
        _pulsing=enable;
        PrayerIndicator.BeginAnimation(OpacityProperty,null);
        PrayerIndicator.Opacity=1;
        if (enable)
        {
            var pulse=new DoubleAnimation(0.45,1,TimeSpan.FromSeconds(2.8)) { AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,EasingFunction=new SineEase { EasingMode=EasingMode.EaseInOut } };
            Timeline.SetDesiredFrameRate(pulse,15); PrayerIndicator.BeginAnimation(OpacityProperty,pulse);
        }
    }
    private void SoundLoaded(object? sender,AsyncCompletedEventArgs e) => _audioError=e.Error?.Message;
    private void PlayAdhan(bool explicitTest)
    {
        if (_audioError!=null) { if (explicitTest) MessageBox.Show(this,"Unable to load Assets\\takbir.wav\n"+_audioError,"TaskbarPulse"); return; }
        try { _sound.Play(); }
        catch (Exception e) when (e is IOException or InvalidOperationException or TimeoutException) { _audioError=e.Message; if (explicitTest) MessageBox.Show(this,e.Message,"TaskbarPulse"); }
    }
    private void ApplySettings()
    {
        SoundOption.IsChecked=_settings.AdhanSound; PrayerOption.IsChecked=_settings.ShowPrayer;
        ReminderOption.IsChecked=_settings.EyeReminder; EyeOption.IsChecked=_settings.ShowEye; BatteryOption.IsChecked=_settings.ShowBatteries;
        UpdateSectionVisibility();
        EyeAnchor.Visibility=_settings.ShowEye ? Visibility.Visible : Visibility.Collapsed;
        PrayerSection.Visibility=_settings.ShowPrayer ? Visibility.Visible : Visibility.Collapsed;
        EyeAnchor.ToolTip=_settings.EyeReminder ? "Eye rest reminder — click to preview" : "Eye rest reminder paused";
        if (!_settings.EyeReminder) { ResetEyeRest(); EyePopup.IsOpen=false; _popupTimer.Stop(); }
        RefreshLayoutAndPosition();
    }
    private async void OptionChanged(object sender,RoutedEventArgs e)
    {
        bool wasBatteries=_settings.ShowBatteries;
        _settings.AdhanSound=SoundOption.IsChecked; _settings.ShowPrayer=PrayerOption.IsChecked;
        _settings.EyeReminder=ReminderOption.IsChecked; _settings.ShowEye=EyeOption.IsChecked; _settings.ShowBatteries=BatteryOption.IsChecked;
        if (!_settings.AdhanSound) _sound.Stop();
        try { _settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageBox.Show(this,"Unable to save settings.json in the application folder.\n"+ex.Message,"TaskbarPulse"); }
        ApplySettings(); UpdatePrayer();
        if (!wasBatteries && _settings.ShowBatteries) await ScanBatteries();
    }
    private void OpenTrayMenu()
    {
        Native.SetForegroundWindow(_hwnd);
        QuickMenu.PlacementTarget=Strip; QuickMenu.Placement=PlacementMode.MousePoint; QuickMenu.IsOpen=true;
    }
    private void ShowEyePopup()
    {
        _popupTimer.Stop(); _fading=false; _popupHovered=false;
        PopupBody.BeginAnimation(OpacityProperty,null); PopupBody.Opacity=1;
        if (EyeAnchor.Visibility==Visibility.Visible && Opacity>0)
        { EyePopup.PlacementTarget=EyeAnchor; EyePopup.Placement=PlacementMode.Top; }
        else
        {
            // Hiding the icon is independent of disabling reminders.
            var area=SystemParameters.WorkArea;
            EyePopup.PlacementTarget=null; EyePopup.Placement=PlacementMode.AbsolutePoint;
            EyePopup.HorizontalOffset=Math.Max(area.Left,area.Right-390); EyePopup.VerticalOffset=Math.Max(area.Top,area.Bottom-80);
        }
        if (EyePopup.PlacementTarget!=null) { EyePopup.HorizontalOffset=0; EyePopup.VerticalOffset=-8; }
        EyePopup.IsOpen=true;
        _popupRemaining=TimeSpan.FromSeconds(5); StartPopupClock();
    }
    private void StartPopupClock()
    {
        _popupStart=Stopwatch.GetTimestamp();
        _popupTimer.Interval=_popupRemaining>TimeSpan.Zero ? _popupRemaining : TimeSpan.FromMilliseconds(1);
        _popupTimer.Start();
    }
    private void PopupEnter(object sender,MouseEventArgs e)
    {
        _popupHovered=true;
        if (_fading)
        {
            _fading=false; PopupBody.BeginAnimation(OpacityProperty,null); PopupBody.Opacity=1;
            _popupRemaining=TimeSpan.FromSeconds(1);
        }
        else _popupRemaining=TimeSpan.FromMilliseconds(Math.Max(0,(_popupRemaining-Stopwatch.GetElapsedTime(_popupStart)).TotalMilliseconds));
        _popupTimer.Stop();
    }
    private void PopupLeave(object sender,MouseEventArgs e) { _popupHovered=false; if (!_fading && EyePopup.IsOpen) StartPopupClock(); }
    private void PopupClick(object sender,MouseButtonEventArgs e) { e.Handled=true; FadePopup(TimeSpan.FromMilliseconds(150),true); }
    private void FadePopup(TimeSpan duration,bool clicked=false)
    {
        _popupTimer.Stop();
        if (_popupHovered && !clicked) return;
        _fading=true;
        var fade=new DoubleAnimation(0,duration) { EasingFunction=new SineEase() };
        fade.Completed+=(_,_) => { if (!_fading) return; EyePopup.IsOpen=false; _fading=false; PopupBody.BeginAnimation(OpacityProperty,null); PopupBody.Opacity=1; };
        PopupBody.BeginAnimation(OpacityProperty,fade);
    }
    private void StartEyeRest()
    {
        if (_eyeResting) return;
        _eyeResting=true; _eyeRestStarted=Stopwatch.GetTimestamp();
        EyeIcon.Stroke=Gauge.Red;
        _eyeRestTimer.Interval=TimeSpan.FromSeconds(20); _eyeRestTimer.Start();
        ShowEyePopup();
    }
    private void FinishEyeRest()
    {
        var remaining=TimeSpan.FromSeconds(20)-Stopwatch.GetElapsedTime(_eyeRestStarted);
        if (remaining>TimeSpan.Zero) { _eyeRestTimer.Interval=remaining; return; }
        ResetEyeRest();
    }
    private void ResetEyeRest()
    {
        _eyeRestTimer.Stop(); _eyeResting=false; EyeIcon.Stroke=Gauge.Green;
        _activity.Reset(); _activityClock.Restart();
    }
    private void PreviewEyeRest(object sender,MouseButtonEventArgs e) { StartEyeRest(); e.Handled=true; }
    private void TestAdhan(object sender,RoutedEventArgs e) => PlayAdhan(true);
    private void ExitApplication(object sender,RoutedEventArgs e) => Close();
    protected override void OnClosed(EventArgs e)
    {
        _closed=true; _deviceRefreshTimer.Stop(); if(_deviceNotifications!=IntPtr.Zero) Native.UnregisterDeviceNotification(_deviceNotifications); _taskbarEvents?.Dispose(); _appButtons.Changed-=TaskbarButtonsChanged; _appButtons.Dispose(); _placementTimer.Stop(); _activityTimer.Stop(); _batteryTimer.Stop(); _prayerTimer.Stop(); _popupTimer.Stop(); _eyeRestTimer.Stop();
        SetPulse(false); EyePopup.IsOpen=false; QuickMenu.IsOpen=false;
        _source?.RemoveHook(WindowMessage); _tray.Dispose();
        _sound.Stop(); _sound.Dispose(); base.OnClosed(e);
    }
}
