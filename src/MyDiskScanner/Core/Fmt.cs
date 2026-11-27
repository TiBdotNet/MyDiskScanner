using System;
using System.Globalization;
using MyDiskScanner.Services;

namespace MyDiskScanner.Core;

/// <summary>Mise en forme des nombres, tailles et dates selon la langue choisie.</summary>
public static class Fmt
{
    static CultureInfo _culture = CultureInfo.GetCultureInfo("en-US");
    static string[] _units = ["KB", "MB", "GB", "TB", "PB"];
    static string _bytes = "bytes";

    /// <summary>Recharge la culture et les unités après un changement de langue.</summary>
    public static void Refresh()
    {
        _culture = Loc.Culture;
        _units = [Loc.T("Unit.KB"), Loc.T("Unit.MB"), Loc.T("Unit.GB"), Loc.T("Unit.TB"), Loc.T("Unit.PB")];
        _bytes = Loc.T("Unit.Bytes");
    }

    public static string Size(long bytes)
    {
        if (bytes < 1024) return bytes.ToString("N0", _culture) + " " + _bytes;
        double v = bytes;
        int i = -1;
        do { v /= 1024; i++; } while (v >= 1024 && i < _units.Length - 1);
        return v.ToString("0.0", _culture) + " " + _units[i];
    }

    public static string Count(long n) => n.ToString("N0", _culture);

    public static string Percent(double fraction) => (fraction * 100).ToString("0.0", _culture) + " %";

    public static string Date(DateTime utc) =>
        utc.Year < 1980 ? "" : utc.ToLocalTime().ToString("g", _culture);

    public static string Duration(TimeSpan t) =>
        t.TotalSeconds < 60
            ? Loc.F("Unit.Seconds", t.TotalSeconds.ToString("0.0", _culture))
            : Loc.F("Unit.MinSec", (int)t.TotalMinutes, t.Seconds.ToString("00"));
}
