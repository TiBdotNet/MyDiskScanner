using System;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using MyDiskScanner.Services;

namespace MyDiskScanner;

public partial class AboutWindow : Window
{
    public const string Developer = "ThinkInBytes";
    public const string BitcoinAddress = "bc1qnkz2690kvm93weg0yd93vmd3jskn3mxwme59an";

    readonly DispatcherTimer _copiedTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    public AboutWindow()
    {
        InitializeComponent();
        FlowDirection = Loc.FlowDirection;
        BtcAddress.Text = BitcoinAddress;
        UpdateTexts();
        SourceInitialized += (_, _) =>
            NativeMethods.ApplyTitleBar(this, ThemeManager.IsDark, ThemeManager.GetColor("PanelBrush"), ThemeManager.GetColor("TextBrush"));
        _copiedTimer.Tick += (_, _) => ResetCopyButton();
        Closed += (_, _) => _copiedTimer.Stop();
    }

    void UpdateTexts()
    {
        var v = Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(1, 0, 0);
        VersionText.Text = Loc.F("About.Version", $"{v.Major}.{v.Minor}.{v.Build}");
        DeveloperText.Text = Loc.F("About.DevelopedBy", Developer);
    }

    void BtcAddress_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => BtcAddress.SelectAll();

    void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(BitcoinAddress);
            CopyIcon.Text = "";
            CopyText.Text = Loc.T("About.Copied");
            _copiedTimer.Stop();
            _copiedTimer.Start();
        }
        catch { }
    }

    void ResetCopyButton()
    {
        _copiedTimer.Stop();
        CopyIcon.Text = "";
        CopyText.Text = Loc.T("About.Copy");
    }

    /// <summary>Ouvre le portefeuille Bitcoin installé (lien « bitcoin: »).</summary>
    void Wallet_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("bitcoin:" + BitcoinAddress) { UseShellExecute = true }); }
        catch
        {
            // Aucun portefeuille associé : on copie l'adresse à la place.
            Copy_Click(sender, e);
        }
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
