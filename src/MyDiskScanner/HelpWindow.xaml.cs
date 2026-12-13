using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MyDiskScanner.Services;

namespace MyDiskScanner;

/// <summary>
/// Documentation de l'application. Le texte vient des tables de traduction (Help.{id}.Title / .Body) :
/// paragraphes séparés par une ligne vide, puces « - », et « touche | action » pour les raccourcis.
/// </summary>
public partial class HelpWindow : Window
{
    public sealed record Section(string Id, string Glyph)
    {
        public string Title => Loc.T($"Help.{Id}.Title");
    }

    static readonly Section[] Sections =
    [
        new("start", ""),
        new("drives", ""),
        new("scan", ""),
        new("tree", ""),
        new("map", ""),
        new("sizes", ""),
        new("extensions", ""),
        new("search", "\uE721"),
        new("actions", ""),
        new("cleanup", ""),
        new("settings", ""),
        new("shortcuts", ""),
        new("performance", ""),
    ];

    readonly Dictionary<Section, FrameworkElement> _anchors = new();
    bool _syncingNav;

    public HelpWindow()
    {
        InitializeComponent();
        FlowDirection = Loc.FlowDirection;
        Loc.Changed += Build;
        ThemeManager.Changed += ApplyTitleBar;
        SourceInitialized += (_, _) => ApplyTitleBar();
        Closed += (_, _) =>
        {
            Loc.Changed -= Build;
            ThemeManager.Changed -= ApplyTitleBar;
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Build();
    }

    void ApplyTitleBar() =>
        NativeMethods.ApplyTitleBar(this, ThemeManager.IsDark, ThemeManager.GetColor("PanelBrush"), ThemeManager.GetColor("TextBrush"));

    /// <summary>Ouvre la fenêtre directement sur une section (ex. « cleanup »).</summary>
    public void ShowSection(string id)
    {
        var s = Sections.FirstOrDefault(x => x.Id == id);
        if (s != null) NavList.SelectedItem = s;
    }

    void Build()
    {
        var selected = NavList.SelectedItem as Section;
        NavList.ItemsSource = null;
        NavList.ItemsSource = Sections;
        ContentPanel.Children.Clear();
        _anchors.Clear();

        foreach (var s in Sections)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, _anchors.Count == 0 ? 0 : 34, 0, 10) };
            var icon = new TextBlock { Text = s.Glyph, FontSize = 20, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            icon.SetResourceReference(StyleProperty, "IconText");
            icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            header.Children.Add(icon);
            header.Children.Add(new TextBlock { Text = s.Title, FontSize = 19, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            ContentPanel.Children.Add(header);
            _anchors[s] = header;

            var body = Loc.T($"Help.{s.Id}.Body");
            if (s.Id == "shortcuts") ContentPanel.Children.Add(BuildShortcuts(body));
            else foreach (var block in body.Split("\n\n")) ContentPanel.Children.Add(BuildBlock(block));
        }

        _syncingNav = true;
        NavList.SelectedItem = selected ?? Sections[0];
        _syncingNav = false;
    }

    static FrameworkElement BuildBlock(string block)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        foreach (var raw in block.Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0) continue;
            if (line.StartsWith("- "))
            {
                var g = new Grid { Margin = new Thickness(4, 2, 0, 4) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                var dot = new TextBlock { Text = "•", FontSize = 14, LineHeight = 21 };
                dot.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                g.Children.Add(dot);
                var t = Paragraph(line[2..]);
                Grid.SetColumn(t, 1);
                g.Children.Add(t);
                panel.Children.Add(g);
            }
            else panel.Children.Add(Paragraph(line));
        }
        return panel;
    }

    static TextBlock Paragraph(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        FontSize = 13.5,
        LineHeight = 21,
        Margin = new Thickness(0, 0, 0, 2),
    };

    /// <summary>Tableau des raccourcis : touches en « capsules », action à côté.</summary>
    static FrameworkElement BuildShortcuts(string body)
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        int row = 0;
        foreach (var line in body.Split('\n'))
        {
            var parts = line.Split('|', 2);
            if (parts.Length != 2) continue;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var keys = new WrapPanel { Margin = new Thickness(0, 4, 18, 4), VerticalAlignment = VerticalAlignment.Center };
            foreach (var token in parts[0].Trim().Split(" / "))
            {
                if (keys.Children.Count > 0)
                {
                    var sep = new TextBlock { Text = "/", Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
                    sep.SetResourceReference(TextBlock.ForegroundProperty, "SubtleTextBrush");
                    keys.Children.Add(sep);
                }
                var cap = new Border
                {
                    CornerRadius = new CornerRadius(5),
                    BorderThickness = new Thickness(1, 1, 1, 2),
                    Padding = new Thickness(8, 2, 8, 2),
                    Child = new TextBlock { Text = token.Trim(), FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12 },
                };
                cap.SetResourceReference(Border.BackgroundProperty, "CardBrush");
                cap.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
                keys.Children.Add(cap);
            }
            Grid.SetRow(keys, row);
            grid.Children.Add(keys);

            var action = Paragraph(parts[1].Trim());
            action.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(action, row);
            Grid.SetColumn(action, 1);
            grid.Children.Add(action);
            row++;
        }
        return grid;
    }

    void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingNav || NavList.SelectedItem is not Section s || !_anchors.TryGetValue(s, out var anchor)) return;
        ContentScroll.UpdateLayout();
        var y = anchor.TransformToAncestor(ContentPanel).Transform(new Point(0, 0)).Y;
        ContentScroll.ScrollToVerticalOffset(y);
    }

    /// <summary>La section visible est surlignée dans le menu pendant le défilement.</summary>
    void ContentScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_anchors.Count == 0 || !IsLoaded) return;
        Section? current = Sections[0];
        foreach (var s in Sections)
        {
            var y = _anchors[s].TransformToAncestor(ContentPanel).Transform(new Point(0, 0)).Y;
            if (y <= ContentScroll.VerticalOffset + 40) current = s;
        }
        if (ContentScroll.VerticalOffset >= ContentScroll.ScrollableHeight - 1) current = Sections[^1];
        if (ReferenceEquals(NavList.SelectedItem, current)) return;
        _syncingNav = true;
        NavList.SelectedItem = current;
        _syncingNav = false;
    }
}
