using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace MyDiskScanner.Services;

public sealed class AppSettings
{
    public string Theme { get; set; } = "system";
    /// <summary>"physical" (taille sur disque, défaut) ou "logical".</summary>
    public string SizeMode { get; set; } = "physical";
    /// <summary>Code de langue (« fr », « en »…). Vide : langue de Windows.</summary>
    public string Language { get; set; } = "";
    /// <summary>Affiche une case « espace libre » pour chaque lecteur analysé.</summary>
    public bool ShowFreeSpace { get; set; }

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MyDiskScanner", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch { }
    }
}

public static class ThemeManager
{
    static ResourceDictionary? _current;

    public static bool IsDark { get; private set; }
    public static event Action? Changed;

    public static void Apply(bool dark)
    {
        IsDark = dark;
        var app = Application.Current;
        app.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light; // contrôles Fluent (barres de défilement, menus…)

        var md = app.Resources.MergedDictionaries;
        var old = _current;
        if (old == null)
        {
            foreach (var d in md)
            {
                var src = d.Source?.OriginalString ?? "";
                if (src.EndsWith("AppDark.xaml", StringComparison.OrdinalIgnoreCase) ||
                    src.EndsWith("AppLight.xaml", StringComparison.OrdinalIgnoreCase)) { old = d; break; }
            }
        }
        var nd = new ResourceDictionary
        {
            Source = new Uri($"/MyDiskScanner;component/Themes/App{(dark ? "Dark" : "Light")}.xaml", UriKind.Relative),
        };
        int idx = old != null ? md.IndexOf(old) : -1;
        if (idx >= 0) md[idx] = nd; else md.Add(nd);
        _current = nd;
        Changed?.Invoke();
    }

    public static bool SystemPrefersDark()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    public static Color GetColor(string key) =>
        Application.Current.TryFindResource(key) is SolidColorBrush b ? b.Color : Colors.Gray;
}

public static class NativeMethods
{
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    const int DWMWA_CAPTION_COLOR = 35;
    const int DWMWA_TEXT_COLOR = 36;

    /// <summary>Barre de titre sombre/claire assortie à la barre d'outils (Windows 11).</summary>
    public static void ApplyTitleBar(Window w, bool dark, Color caption, Color text)
    {
        var h = new WindowInteropHelper(w).Handle;
        if (h == IntPtr.Zero) return;
        try
        {
            int v = dark ? 1 : 0;
            DwmSetWindowAttribute(h, DWMWA_USE_IMMERSIVE_DARK_MODE, ref v, 4);
            int c = caption.R | (caption.G << 8) | (caption.B << 16);
            DwmSetWindowAttribute(h, DWMWA_CAPTION_COLOR, ref c, 4);
            int t = text.R | (text.G << 8) | (text.B << 16);
            DwmSetWindowAttribute(h, DWMWA_TEXT_COLOR, ref t, 4);
        }
        catch { }
    }
}
