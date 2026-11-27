using System.Windows;
using System.Windows.Threading;
using MyDiskScanner.Services;

namespace MyDiskScanner;

public partial class App : Application
{
    public static AppSettings Settings { get; private set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        Settings = AppSettings.Load();
        Loc.SetLanguage(string.IsNullOrEmpty(Settings.Language) ? Loc.DefaultCode() : Settings.Language);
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

    static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, Loc.T("App.UnexpectedError"), MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
