using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Batoulapps.Adhan;
using Batoulapps.Adhan.Internal;

namespace TaskbarPulse;
public sealed record PrayerEntry(string Name, DateTime Utc);
public sealed class PrayerSchedule
{
    public static string FormatCountdown(string name,int minutes,bool compact=false)
    {
        minutes=Math.Max(0,minutes);
        string duration=minutes<60 ? $"{minutes}m" : minutes%60==0 ? $"{minutes/60}h" : $"{minutes/60}h {minutes%60}m";
        return compact ? $"{name} {duration}" : $"{name} - {duration} left";
    }
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Arab Standard Time");
    private DateTime _day;
    private readonly List<PrayerEntry> _entries = new(15);
    public void Ensure(DateTime utc)
    {
        var day = TimeZoneInfo.ConvertTimeFromUtc(utc, Zone).Date;
        if (_day == day) return;
        _day = day;
        _entries.Clear();
        for (int offset = -1; offset <= 1; offset++)
        {
            var date = day.AddDays(offset);
            var parameters = CalculationMethod.UMM_AL_QURA.GetParameters();
            // Current Umm al-Qura dawn angle. Ramadan Isha is 120 rather than 90 minutes.
            parameters.FajrAngle = 18.5;
            if (new UmAlQuraCalendar().GetMonth(date) == 9) parameters.IshaInterval = 120;
            var times = new PrayerTimes(new Coordinates(22.3095, 39.1044), DateComponents.From(date), parameters);
            Add("Fajr", times.Fajr); Add("Dhuhr", times.Dhuhr); Add("Asr", times.Asr);
            Add("Maghrib", times.Maghrib); Add("Isha", times.Isha);
        }
        _entries.Sort((a,b) => a.Utc.CompareTo(b.Utc));
    }
    private void Add(string name, DateTime utc) => _entries.Add(new(name, DateTime.SpecifyKind(utc, DateTimeKind.Utc)));
    public PrayerEntry Next(DateTime utc) { Ensure(utc); return _entries.First(p => p.Utc > utc); }
    public PrayerEntry Previous(DateTime utc) { Ensure(utc); return _entries.Last(p => p.Utc <= utc); }
    public IReadOnlyList<PrayerEntry> Entries => _entries;
}

// Isolated from UI so clock boundaries and idleness can be tested without waiting.
public sealed class EyeActivity
{
    public TimeSpan Active { get; private set; }
    public void Reset() => Active = TimeSpan.Zero;
    public bool Advance(TimeSpan elapsed, TimeSpan idle, bool enabled)
    {
        if (!enabled) { Reset(); return false; }
        // Ignore suspend/resume gaps. Count only the part before the two-minute idle boundary.
        if (elapsed <= TimeSpan.Zero || elapsed > TimeSpan.FromSeconds(30)) return false;
        var inactive = TimeSpan.FromSeconds(Math.Max(0, idle.TotalSeconds - 120));
        Active += elapsed > inactive ? elapsed - inactive : TimeSpan.Zero;
        if (Active < TimeSpan.FromMinutes(20)) return false;
        Reset(); return true;
    }
}

public sealed class PrayerAlarm
{
    private DateTime _last;
    private DateTime _announced;
    public PrayerAlarm(DateTime now) => _last = now;
    public bool Advance(DateTime now, PrayerEntry previous)
    {
        bool due = now >= _last && previous.Utc > _last && previous.Utc <= now
            && now - previous.Utc < TimeSpan.FromSeconds(30) && previous.Utc > _announced;
        _last = now;
        if (due) _announced = previous.Utc;
        return due;
    }
}
