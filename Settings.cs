using System;
using System.IO;
using System.Text.Json;

namespace TaskbarPulse;
public sealed class Settings
{
    public bool AdhanSound { get; set; } = true;
    public bool ShowPrayer { get; set; } = true;
    public bool EyeReminder { get; set; } = true;
    public bool ShowEye { get; set; } = true;
    public bool ShowBatteries { get; set; } = true;
    public static string FilePath => Path.Combine(AppContext.BaseDirectory, "settings.json");
    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }
    public void Save(string? path = null)
    {
        path ??= FilePath;
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, path, true);
    }
}
