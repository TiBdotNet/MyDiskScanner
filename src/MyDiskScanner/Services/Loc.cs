using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;

namespace MyDiskScanner.Services;

public sealed record Language(string Code, string NativeName, string Culture, bool RightToLeft = false);

/// <summary>
/// Traductions de l'interface. Les tables sont des JSON embarqués (Lang/xx.json, clé → texte) ;
/// une clé absente retombe sur l'anglais. Le changement de langue est instantané : le XAML se lie
/// à l'indexeur (<c>{l:Tr Clé}</c>) et le code s'abonne à <see cref="Changed"/>.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    /// <summary>Langues proposées, dans leur propre langue.</summary>
    public static readonly IReadOnlyList<Language> Languages =
    [
        new("en", "English", "en-US"),
        new("fr", "Français", "fr-FR"),
        new("es", "Español", "es-ES"),
        new("pt", "Português", "pt-BR"),
        new("it", "Italiano", "it-IT"),
        new("de", "Deutsch", "de-DE"),
        new("nl", "Nederlands", "nl-NL"),
        new("sv", "Svenska", "sv-SE"),
        new("nb", "Norsk", "nb-NO"),
        new("da", "Dansk", "da-DK"),
        new("fi", "Suomi", "fi-FI"),
        new("pl", "Polski", "pl-PL"),
        new("cs", "Čeština", "cs-CZ"),
        new("hu", "Magyar", "hu-HU"),
        new("ro", "Română", "ro-RO"),
        new("el", "Ελληνικά", "el-GR"),
        new("tr", "Türkçe", "tr-TR"),
        new("uk", "Українська", "uk-UA"),
        new("ru", "Русский", "ru-RU"),
        new("ar", "العربية", "ar-EG", RightToLeft: true),
        new("ja", "日本語", "ja-JP"),
        new("zh", "中文（简体）", "zh-CN"),
        new("ko", "한국어", "ko-KR"),
    ];

    // Les champs statiques s'initialisent dans l'ordre du fichier : Languages, puis Current/Culture, puis I.
    public static Language Current { get; private set; } = Languages[0];
    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo(Languages[0].Culture);

    public static Loc I { get; } = new();

    Dictionary<string, string> _strings = new();
    readonly Dictionary<string, string> _fallback;

    Loc() => _fallback = LoadTable("en") ?? new();

    public static FlowDirection FlowDirection => Current.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <summary>Après un changement de langue (textes construits par le code).</summary>
    public static event Action? Changed;
    public event PropertyChangedEventHandler? PropertyChanged;

    public string this[string key] =>
        _strings.TryGetValue(key, out var s) ? s : _fallback.TryGetValue(key, out var f) ? f : key;

    public static string T(string key) => I[key];
    public static string F(string key, params object?[] args) => string.Format(Culture, I[key], args);

    /// <summary>Langue de Windows si elle est disponible, sinon l'anglais.</summary>
    public static string DefaultCode()
    {
        var ui = CultureInfo.CurrentUICulture;
        foreach (var c in new[] { ui.Name, ui.TwoLetterISOLanguageName })
        {
            if (c is "no" or "nn" or "nb-NO") return "nb";
            var hit = Languages.FirstOrDefault(l => l.Code == c || l.Culture.Equals(c, StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit.Code;
        }
        return "en";
    }

    public static void SetLanguage(string code)
    {
        var lang = Languages.FirstOrDefault(l => l.Code == code) ?? Languages[0];
        Current = lang;
        Culture = CultureInfo.GetCultureInfo(lang.Culture);
        I._strings = lang.Code == "en" ? I._fallback : LoadTable(lang.Code) ?? new();
        CultureInfo.CurrentUICulture = Culture;
        Core.Fmt.Refresh();
        I.PropertyChanged?.Invoke(I, new PropertyChangedEventArgs(Binding.IndexerName));
        if (Application.Current != null)
            foreach (Window w in Application.Current.Windows) w.FlowDirection = FlowDirection;
        Changed?.Invoke();
    }

    static Dictionary<string, string>? LoadTable(string code)
    {
        try
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"MyDiskScanner.Lang.{code}.json");
            if (s == null) return null;
            return JsonSerializer.Deserialize<Dictionary<string, string>>(s);
        }
        catch { return null; }
    }
}

/// <summary>Texte traduit en XAML : <c>Text="{l:Tr Toolbar.Scan}"</c>. Se met à jour au changement de langue.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TrExtension : MarkupExtension
{
    public TrExtension() { }
    public TrExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider sp) =>
        new Binding($"[{Key}]") { Source = Loc.I, Mode = BindingMode.OneWay }.ProvideValue(sp);
}
