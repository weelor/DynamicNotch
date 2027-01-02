using System.Text.Json;
using System.Globalization;
using Microsoft.Win32;

namespace DynamicNotch;

internal static class Texts
{
    internal static bool English;
    public static string T(string ru, string en) => English ? en : ru;
    public static string Time(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) return "0:00";
        var s = (long)seconds;
        return s < 3600 ? $"{s / 60}:{s % 60:00}" : $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}";
    }
    internal static void Issue(Exception e, [System.Runtime.CompilerServices.CallerMemberName] string source = "")
    {
        // Keep a small, local diagnostic log without track, file or notification contents.
        try
        {
            lock (typeof(Texts))
            {
                Directory.CreateDirectory(Preferences.Folder);
                var path = Path.Combine(Preferences.Folder, "status.log");
                if (new FileInfo(path) is { Exists: true, Length: > 128000 }) File.Delete(path);
                File.AppendAllText(path, $"{DateTime.Now:s} {source}/{e.TargetSite?.Name} {e.GetType().Name} {e.HResult:X8}\n");
            }
        }
        catch { }
    }
    internal static void Safely(Action action) { try { action(); } catch (Exception e) { Issue(e); } }
    internal static void Post(Action action) => Application.Current?.Dispatcher.InvokeAsync(() => Safely(action));
    public static Timer Pulse(int ms, Action tick, bool once = false)
    {
        var t = new Timer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { if (once) t.Stop(); Safely(tick); };
        return t;
    }
    public static void Restart(this Timer t) { t.Stop(); t.Start(); }
}

internal sealed class Preferences
{
    public bool EnglishUI { get; set; }
    public bool Island { get; set; }
    public double Width { get; set; } = 212;
    public double Height { get; set; } = 36;
    public double Radius { get; set; } = 18;
    public double Gap { get; set; }
    public double Alpha { get; set; } = 1;
    public string Tint { get; set; } = "#000000";
    public double Speed { get; set; } = 1;
    public double Bounce { get; set; } = .52;
    public bool Motion { get; set; } = true;
    public bool Hover { get; set; } = true;
    public bool Pinned { get; set; }
    public bool HideFull { get; set; }
    public string Monitor { get; set; } = "";
    public int Idle { get; set; }
    public bool Media { get; set; } = true;
    public bool SaveInPlayer { get; set; } = true;
    public bool Spectrum { get; set; } = true;
    public int Style { get; set; }
    public bool CoverGlow { get; set; } = true;
    public bool Wheel { get; set; } = true;
    public bool Toasts { get; set; }
    public bool Private { get; set; }
    public string Blocked { get; set; } = "";
    public int Seconds { get; set; } = 5;
    public bool SystemEvents { get; set; } = true;
    public bool Mic { get; set; } = true;
    public bool Stats { get; set; } = true;
    public bool Files { get; set; } = true;
    public bool Clocks { get; set; } = true;
    public bool Eco { get; set; }
    public int Minutes { get; set; } = 5;
    public string ExpandKey { get; set; } = "Ctrl+Alt+N";
    public string PinKey { get; set; } = "Ctrl+Alt+P";
    public string SettingsKey { get; set; } = "Ctrl+Alt+S";
    public bool ClipHistory { get; set; }
    public bool ClipAlerts { get; set; } = true;
    public bool ClipPreview { get; set; }
    public bool ClipTextPreview { get; set; }
    public bool ClipLive { get; set; }
    public double ClipSeconds { get; set; } = 1.75;
    public int ClipLimit { get; set; } = 200;
    public int ClipMB { get; set; } = 256;
    public int ClipDays { get; set; } = 30;
    public bool ClipText { get; set; } = true;
    public bool ClipImages { get; set; } = true;
    public bool ClipFiles { get; set; } = true;
    public bool ClipPrivate { get; set; }
    public string ClipExcluded { get; set; } = "";
    public string ClipKey { get; set; } = "Ctrl+Alt+B";
    public int ShortcutLayout { get; set; }
    public bool Translator { get; set; } = true;
    public string TranslateKey { get; set; } = "Ctrl+Alt+T";
    public string TargetLanguage { get; set; } = "ru";
    public bool RememberTranslations { get; set; } = true;
    public int Provider { get; set; }
    public bool ScreenOcr { get; set; } = true;
    public int OcrLanguage { get; set; }
    public bool OcrCopy { get; set; }
    public bool OcrTranslate { get; set; }
    public string OcrKey { get; set; } = "Ctrl+Alt+O";
    public string RegionTranslateKey { get; set; } = "Ctrl+Alt+R";
    public bool Vpn { get; set; } = true;
    public string VpnKey { get; set; } = "Ctrl+Alt+V";
    public string VpnClient { get; set; } = "Auto";
    public string VpnProfile { get; set; } = "";
    public bool VpnIndicator { get; set; } = true;
    public bool VpnAlerts { get; set; } = true;
    public DateTime ClipResumeUtc { get; set; }
    internal double Offset => Gap + (Island ? 10 : 0);
    internal static string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DynamicNotch");
    static string FileName => Path.Combine(Folder, "settings.json");
    internal static Preferences Load()
    {
        try
        {
            if (File.Exists(FileName))
            {
                var p = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FileName)) ?? new();
                p.Normalize();
                return p;
            }
        }
        catch (Exception e) { Issue(e); }
        return new();
    }
    internal void Normalize()
    {
        Width = Math.Clamp(Width, 140, 380); Height = Math.Clamp(Height, 28, 64); Gap = Math.Clamp(Gap, 0, 100);
        Radius = Math.Clamp(Radius, 6, 36); Alpha = Math.Clamp(Alpha, .45, 1);
        Speed = Math.Clamp(Speed, .4, 2.2); Bounce = Math.Clamp(Bounce, 0, 1);
        Idle = Math.Clamp(Idle, 0, 2); Style = Math.Clamp(Style, 0, 2);
        Seconds = Math.Clamp(Seconds, 2, 30); Minutes = Math.Clamp(Minutes, 1, 599);
        if (!System.Text.RegularExpressions.Regex.IsMatch(Tint ?? "", "^#[a-fA-F0-9]{6}$")) Tint = "#000000";
        ClipLimit = Math.Clamp(ClipLimit, 10, 1000);
        ClipMB = Math.Clamp(ClipMB, 16, 2048);
        ClipSeconds = Math.Clamp(ClipSeconds, 1, 5);
        if (ClipDays is not (0 or 1 or 7 or 30)) ClipDays = 30;
        if (ShortcutLayout < 2)
        {
            // Migrate only the two factory defaults that overlap the new commands.
            if (SettingsKey == "Ctrl+Alt+O") SettingsKey = "Ctrl+Alt+S";
            if (ClipKey == "Ctrl+Alt+V") ClipKey = "Ctrl+Alt+B";
            ShortcutLayout = 2;
        }
        TranslateKey ??= ""; OcrKey ??= ""; RegionTranslateKey ??= ""; VpnKey ??= "";
        VpnProfile ??= "";
        if (VpnClient is not ("Windows" or "Happ" or "INCY")) VpnClient = "Auto";
        if (!Languages.Codes.Contains(TargetLanguage)) TargetLanguage = "ru";
        OcrLanguage = Math.Clamp(OcrLanguage, 0, 2);
        Provider = Math.Clamp(Provider, 0, 1);
        ClipExcluded ??= ""; ClipKey ??= "";
        Monitor ??= ""; Blocked ??= ""; ExpandKey ??= ""; PinKey ??= ""; SettingsKey ??= "";
    }
    internal bool Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(FileName + ".tmp", FileName, true);
            return true;
        }
        catch (Exception e) { Issue(e); return false; }
    }
    public bool Excluded(string app, string id) => Blocked.Split([',', ';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Any(s => app.Contains(s, StringComparison.OrdinalIgnoreCase) || id.Contains(s, StringComparison.OrdinalIgnoreCase));
}

internal static class Launch
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static bool Packaged { get { try { _ = Windows.ApplicationModel.Package.Current.Id; return true; } catch { return false; } } }
    public static bool Auto
    {
        get { using var reg = Registry.CurrentUser.OpenSubKey(Key); return reg?.GetValue("DynamicNotch") != null; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(Key);
            if (value) k.SetValue("DynamicNotch", $"\"{Environment.ProcessPath}\" --startup");
            else k.DeleteValue("DynamicNotch", false);
        }
    }
    public static void Open(string target) => Safely(() => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }));
}

internal sealed class Chrono
{
    public readonly Stopwatch Clock = new(), Watch = new();
    public int Minutes;
    public double Left => Math.Max(0, Minutes * 60 - Clock.Elapsed.TotalSeconds);
    public bool Live => Clock.IsRunning || Watch.IsRunning;
    public bool Finish()
    {
        if (!Clock.IsRunning || Left > 0) return false;
        Clock.Reset();
        return true;
    }
    public static void Toggle(Stopwatch sw) { if (sw.IsRunning) sw.Stop(); else sw.Start(); }
}
