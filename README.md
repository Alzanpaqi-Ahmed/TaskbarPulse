# TaskbarPulse

Windows 11 WPF overlay for peripheral batteries, KAUST prayer countdowns, and eye-rest reminders.

## Launch

Run `bin\Release\TaskbarPillReady\TaskbarPulse.exe` (.NET Desktop Runtime 8). Starting a regular instance gracefully closes previous TaskbarPulse windows before taking the single-instance mutex. Preferences remain in settings.json beside the executable.

## Battery providers

`DeviceBatteryScanner.Scan()` merges providers and returns Mouse, Keyboard and Headset records with nullable Percentage and IsCharging. `HpDongleScanner` remains as a compatibility entry point; it is no longer a vendor-specific scanner.

- Windows SetupAPI: device class/name classification, battery property `{104EA319-6EE2-4701-BD47-8DDBF425BBE5},2`, and a best-effort read of the documented BatteryPlusCharging key `{49CD1F76-5626-4B17-A4E8-18B4AA1A2213},22`. That charging value is a shell property and is not available through PnP on every driver. Values 101–200 encode charging plus percentage; 201 and above are unknown. Missing charging information is returned as false, not a verified discharging state.
- Standard HID through HidSharp 2.1.0: classify by top-level HID usage/name; decode descriptor-defined Battery Strength at page0x06/usage0x20, Relative State of Charge at page0x85/usage0x64, and Charging at page0x85/usage0x44. Usage page0x05 is Gaming Controls and is not treated as a battery field. Standard feature/input decoding uses descriptor-defined battery fields. HP/OEM endpoints additionally receive bounded diagnostic probes across all top-level usage pages, including vendor and consumer collections.
- Logitech HID++ 2.0: discover feature indices, inspect device type and query battery features0x1004/0x1000 on receiver slots1–6 or direct device0xFF. Replies must match slot, feature, function and software ID. Charging statuses1/2/4 are recognized. Voltage-only0x1001, legacy HID++1.0 and proprietary gaming headset protocols are not implemented.
- Every connected HID vendor is scanned without a VID whitelist. Endpoints are grouped by physical USB ancestor plus VID/PID, with an endpoint-specific fallback when the parent is unavailable. This keeps identical receivers separate. Mouse + keyboard + vendor/consumer collections identify composite candidates; topology alone does not prove wireless capability. Native advertised GetFeature reports and short vendor-only input probes are inspected across all vendors. A single-kind receiver can supply ownership for a standard battery field; ambiguous composite fields remain unassigned. VID matching alone does not define a battery protocol. An unknown proprietary descriptor is logged and stays unknown; the program does not send guessed vendor commands or interpret arbitrary bytes as percentages.

HidSharp's Windows GetFeature has no cancellable timeout. HID access therefore runs in a short-lived worker with a seven-second probe budget and a ten-second parent deadline. Completed results are preserved if a driver stalls; the parent kills only its own worker. A rotating interface cursor prevents the first slow device from starving later devices. The latest scan overwrites battery_debug.txt and battery_scan.log with all present PnP/HID devices, IsConnected/status, VID/PID, vendor-independent feature report bytes and unsupported cases. Ordinary keyboard, mouse and consumer input contents are excluded. The fallback poll runs every15 seconds outside the UI thread. WM_DEVICECHANGE notifications coalesce for250ms and immediately request a fast PnP pass independently of a slow HID probe. Generation checks prevent older scans from restoring disconnected devices.

A wired-only or unavailable device has a null percentage and is hidden. Values outside1–100 are hidden. A low battery turns red at20% or below only when charging is not reported. Known charging displays a lightning bolt next to the percentage and stays green.

One slot is shown for each type. If several devices match, known charging and HID results take priority, then the provider's first valid result. Cached Windows levels require DEVPKEY_Device_IsConnected ({83DA6326-97A6-4088-9453-A1923F573B29},15) to be explicitly true and the native devnode status to be started and problem-free (the SetupAPI equivalent of PnP Status OK). False or unknown connection states suppress cached levels. HID results require a currently present, healthy endpoint and cannot restore an explicitly disconnected device. Connection state is checked again after slow HID reads.

## Visual behavior

Battery arcs and the eye are #22C55E normally and #EF4444 in their alert states. Battery text remains #F5F5F7 and battery tracks #33FFFFFF. The prayer section uses a28px ring with3px cyan #00D4FF progress and dark-slate #334155 track, containing a white mosque silhouette. The eye stays red for a20-second rest independently of popup dismissal. The prayer ring gains a cached red #EF4444 glow (blur8, depth0) in the final three minutes. Its icon group breathes between opacity0.45 and1.0. The mosque stays white; the pulse and glow clear at the prayer boundary and the ring returns cyan. The effect is absent in normal operation. The five-second English eye popup pauses dismissal on hover and fades on click. JSON options remain independent.

Prayer names and countdowns are separate stacked labels: the name is #F5F5F7,11.5px semibold with13px line height; the countdown is #CBD5E1,9.5px with11px line height. The label stack has a6px left margin beside the ring. Countdowns use `35m left`, `2h 15m left`, or `2h left`; they remain two-line in compact mode.

## Positioning and background

The overlay right edge is eight physical pixels left of TrayNotifyWnd. It does not use the width of MSTaskListWClass as a proxy for app icons.

TaskbarPlacement uses System.Windows.Automation on Shell_TrayWnd to inspect visible app-list buttons. Appid/class/ancestor checks restrict selection to app buttons; Start, Search, Widgets, Task View, system tray controls and offscreen buttons are excluded. Physical button rectangles are cached in bulk and the actual rightmost app edge determines `FreeSpace = TrayLeft - AppRight - 16`.

A dedicated MTA worker owns UIA queries. Native WinEvent notifications for taskbar changes, app-window visibility and foreground changes invalidate its snapshot; UIA reads coalesce for150ms and WPF repositions after a100ms debounce. The existing five-second maintenance tick provides a fallback refresh. Managed UIA structure-event subscriptions are deliberately avoided because Explorer can supply null runtime IDs that crash their .NET event decoder. A stalled/unknown provider never blocks the WPF thread: an unconfirmed or expired snapshot uses the safe position above the taskbar.

Normal mode uses the dark pill background #F21F1F1F, six-pixel corner radius and6,2 padding. Compact mode uses four-pixel horizontal spacing/padding and labels such as `Dhuhr 3h` or `Dhuhr 3h 20m`. Full mode keeps `Dhuhr - 3h left`. If compact width still exceeds the confirmed free space, it moves above the taskbar while keeping its eight-pixel horizontal tray anchor. This preserves access to all app buttons on a completely full taskbar; a background alone cannot reserve Explorer space.

The latest decision is written to taskbar-placement.json: confirmed app count/right edge, free space, compact/normal mode, window rectangle and the filtered ID/class/bounds probes. Window/document titles are not retained in this file.

## Memory and checks

A24MiB Windows working-set cap is requested at startup. This limits resident pages, not private committed allocations; it can increase paging. A separate HID worker is also capped, but its temporary working set is additional to the UI process. performance.json reports actual sampled working set, private memory, CPU and whether Windows accepted the cap.

Build and run the opt-in verification modes:

```powershell
dotnet build .\TaskbarPulse.csproj -c Release -o .\bin\Release\TaskbarPillReady
.\bin\Release\TaskbarPillReady\TaskbarPulse.exe --self-test
.\bin\Release\TaskbarPillReady\TaskbarPulse.exe --verify --replace
.\bin\Release\TaskbarPillReady\TaskbarPulse.exe --measure
```

Verification exits automatically, does not save test preferences, and does not play audio. It covers duration boundaries, charging decoding, a synthetic standard HID descriptor, invalid device hiding, color changes, compact layout, tray gap, popups and the real20-second eye-rest cycle. Physical receiver compatibility still requires the actual hardware to expose a supported protocol.

The local hardware scan identifies an HP Wireless Slim Keyboard - Skylab EU receiver03F0:1A4A, with no standard battery field in its accessible descriptors and no Windows battery percentages. Native feature reports03 and05 respond, but their proprietary payloads do not identify separate supported battery fields. It remains hidden; universal proprietary HP receiver support is not claimed.

Prayer calculations use Adhan0.9.0,22.3095/39.1044,Saudi time and Umm al-Qura parameters. Compare against the local mosque timetable before relying on daily alerts.

## References

- https://github.com/IntergatedCircuits/HidSharp
- https://usb.org/sites/default/files/hut1_3_0.pdf
- https://learn.microsoft.com/windows/win32/properties/props-system-devices-batterypluscharging
- https://github.com/Logitech/cpg-docs
- https://github.com/pwr-Solaar/Solaar
- https://github.com/davidpet86/Adhan-csharp

Prayer visual QA writes prayer-normal.png and prayer-alert.png. The alert preview temporarily simulates three minutes remaining without playing audio or changing saved settings.

Universal receiver checks cover composite vendor/consumer collections, physical-parent grouping, identical VID/PID isolation, and unknown battery ownership. Standard Battery Strength is page0x06/usage0x20, not Gaming Controls page0x05. Proprietary reports cannot be decoded solely because a byte lies between1 and100. Logitech VID recognition remains only for its protocol-specific HID++ queries, never as an enumeration filter.
