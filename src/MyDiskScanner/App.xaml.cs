using System.Linq;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using MyDiskScanner.Services;

namespace MyDiskScanner;

public partial class App : Application
{
    public static AppSettings Settings { get; private set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        Settings = AppSettings.Load();
        string lang = Settings.Language;
        if (string.IsNullOrEmpty(lang)) lang = InstallerLanguage() ?? Loc.DefaultCode();
        Loc.SetLanguage(lang);
        bool dark = Settings.Theme switch
        {
            "dark" => true,
            "light" => false,
            _ => ThemeManager.SystemPrefersDark(),
        };
        ThemeManager.Apply(dark);
        Core.FsNode.UsePhysical = Settings.SizeMode != "logical";

        // Une erreur inattendue ne doit jamais faire tomber l'application.
        DispatcherUnhandledException += OnUnhandled;
        base.OnStartup(e);
    }

    /// <summary>Langue choisie dans l'installeur (HKCU pour une installation utilisateur, HKLM pour tous).</summary>
    static string? InstallerLanguage()
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using var k = root.OpenSubKey(@"Software\MyDiskScanner");
                if (k?.GetValue("Language") is string code && Loc.Languages.Any(l => l.Code == code))
                    return code;
            }
            catch { }
        }
        return null;
    }

    static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, Loc.T("App.UnexpectedError"), MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
