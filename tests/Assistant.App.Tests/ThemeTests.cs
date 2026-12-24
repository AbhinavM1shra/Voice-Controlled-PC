using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Assistant.Theme;

namespace Assistant.App.Tests;

/// <summary>Step 1: the theme's files load, the fonts are really used, and the colours follow the user and Windows.</summary>
public class ThemeTests
{
    [Fact]
    public void The_three_colour_files_hold_the_same_keys() => Wpf.Run(() =>
    {
        var light = Keys(ColorSet.Light);
        Assert.NotEmpty(light);
        Assert.Equal(light, Keys(ColorSet.Dark));
        Assert.Equal(light, Keys(ColorSet.HighContrast));

        static string[] Keys(ColorSet set) => [.. ThemeManager.Load(set).Keys.Cast<string>().Order(StringComparer.Ordinal)];
    });

    [Theory]
    [InlineData(ColorSet.Light)]
    [InlineData(ColorSet.Dark)]
    [InlineData(ColorSet.HighContrast)]
    public void Every_colour_is_a_brush(ColorSet set) => Wpf.Run(() =>
    {
        var colors = ThemeManager.Load(set);
        foreach (string key in colors.Keys) Assert.IsType<Brush>(colors[key], exactMatch: false);
    });

    [Theory]
    [InlineData("Shape.xaml")]
    [InlineData("Type.xaml")]
    [InlineData("Icons.xaml")]
    public void Every_other_key_loads(string file) => Wpf.Run(() =>
    {
        var part = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Assistant.Theme;component/{file}") };
        Assert.NotEmpty(part.Keys);
        foreach (var key in part.Keys)
        {
            // The app finds it too, so Theme.xaml merges the file.
            Assert.NotNull(part[key]);
            Assert.NotNull(Wpf.App.TryFindResource(key));
        }
    });

    [Fact]
    public void Every_icon_draws_inside_its_24_by_24_box() => Wpf.Run(() =>
    {
        var icons = new ResourceDictionary { Source = new Uri("pack://application:,,,/Assistant.Theme;component/Icons.xaml") };
        Assert.Equal(70, icons.Count);
        foreach (string key in icons.Keys)
        {
            var bounds = Assert.IsType<Geometry>(icons[key], exactMatch: false).Bounds;
            Assert.False(bounds.IsEmpty, key);
            Assert.True(new Rect(-0.1, -0.1, 24.2, 24.2).Contains(bounds), $"{key} is {bounds}");
        }
    });

    // A font that is not found is replaced by Segoe UI without a word, and a missing weight by a made-up one.
    [Theory]
    [InlineData("Font.Ui", "Figtree", 400)]
    [InlineData("Font.Ui", "Figtree", 500)]
    [InlineData("Font.Ui", "Figtree", 700)]
    [InlineData("Font.Mono", "Roboto Mono", 500)]
    [InlineData("Font.Mono", "Roboto Mono", 700)]
    public void Text_uses_our_own_fonts(string key, string family, int weight) => Wpf.Run(() =>
    {
        var typeface = new Typeface((FontFamily)Wpf.App.FindResource(key), FontStyles.Normal, FontWeight.FromOpenTypeWeight(weight), FontStretches.Normal);
        Assert.True(typeface.TryGetGlyphTypeface(out var glyphs));
        Assert.Contains(family, glyphs.FamilyNames.Values);
        Assert.Equal(weight, glyphs.Weight.ToOpenTypeWeight());
        Assert.Equal(StyleSimulations.None, glyphs.StyleSimulations);
        Assert.EndsWith(".ttf", glyphs.FontUri.ToString(), StringComparison.OrdinalIgnoreCase);
        // The characters the design's words need, so no letter comes from another font.
        foreach (var c in family == "Figtree" ? "AZaz09“”‘’….,?•" : "AZaz09") Assert.True(glyphs.CharacterToGlyphMap.ContainsKey(c), $"no {c}");
    });

    [Fact]
    public void Every_text_style_is_for_text_and_uses_a_theme_font() => Wpf.Run(() =>
    {
        var type = new ResourceDictionary { Source = new Uri("pack://application:,,,/Assistant.Theme;component/Type.xaml") };
        foreach (string key in type.Keys)
        {
            if (!key.StartsWith("Text.", StringComparison.Ordinal)) continue;
            var text = new TextBlock { Text = "Aa", Style = (Style)Wpf.App.FindResource(key) };
            Assert.True(text.FontFamily.Source.EndsWith("#Figtree", StringComparison.Ordinal) || text.FontFamily.Source.EndsWith("#Roboto Mono", StringComparison.Ordinal), key);
        }
    });

    [Theory]
    [InlineData(Appearance.Windows, false, false, ColorSet.Light)]
    [InlineData(Appearance.Windows, true, false, ColorSet.Dark)]
    [InlineData(Appearance.Light, true, false, ColorSet.Light)]
    [InlineData(Appearance.Dark, false, false, ColorSet.Dark)]
    [InlineData(Appearance.Windows, false, true, ColorSet.HighContrast)]
    [InlineData(Appearance.Light, false, true, ColorSet.HighContrast)]
    [InlineData(Appearance.Dark, true, true, ColorSet.HighContrast)]
    public void High_contrast_wins_then_the_users_choice_then_windows(Appearance appearance, bool dark, bool contrast, ColorSet expected) =>
        Assert.Equal(expected, ThemeManager.Choose(appearance, dark, contrast));

    [Fact]
    public void Only_the_colour_file_is_swapped_when_windows_changes() => Wpf.Run(() =>
    {
        bool dark = false, contrast = false;
        var resources = new ResourceDictionary();
        var other = new ResourceDictionary();
        resources.MergedDictionaries.Add(other);
        using var theme = new ThemeManager(resources, () => dark, () => contrast);
        var swaps = 0;
        theme.Changed += (_, _) => swaps++;

        Assert.Equal(Color.FromRgb(0xF9, 0xF9, 0xF9), Canvas());
        theme.Refresh();
        Assert.Equal(0, swaps); // nothing changed

        dark = true;
        theme.Refresh();
        Assert.Equal(ColorSet.Dark, theme.Current);
        Assert.Equal(Color.FromRgb(0x12, 0x13, 0x18), Canvas());

        theme.Appearance = Appearance.Light;
        Assert.Equal(ColorSet.Light, theme.Current);

        contrast = true;
        theme.Refresh();
        Assert.Equal(ColorSet.HighContrast, theme.Current);
        Assert.Equal(SystemColors.WindowColor, Canvas());

        Assert.Equal(3, swaps);
        Assert.Equal(2, resources.MergedDictionaries.Count);
        Assert.Contains(other, resources.MergedDictionaries);

        Color Canvas() => ((SolidColorBrush)resources["Brush.Surface.Canvas"]).Color;
    });

    [Fact]
    public void A_text_on_screen_changes_colour_with_the_theme() => Wpf.Run(() =>
    {
        // WPF tells windows about new app resources, so the text has to be in one. It is not shown.
        var text = new TextBlock { Style = (Style)Wpf.App.FindResource("Text.Body") };
        var window = new Window { Content = text };
        try
        {
            Wpf.App.Theme.Appearance = Appearance.Dark;
            Assert.Equal(Colors.White, ((SolidColorBrush)text.Foreground).Color);
        }
        finally
        {
            Wpf.App.Theme.Appearance = Appearance.Light;
        }
        Assert.Equal(Color.FromRgb(0x25, 0x26, 0x2D), ((SolidColorBrush)text.Foreground).Color);
        window.Close();
    });

    [Fact]
    public void The_app_asks_windows_for_per_monitor_scaling()
    {
        var manifest = File.ReadAllText(Path.Combine(Repo.Root, "src", "Assistant.App", "app.manifest"));
        Assert.Contains(">PerMonitorV2<", manifest);
    }

    [Fact]
    public void The_app_references_only_the_theme_and_the_engine()
    {
        var ours = typeof(App).Assembly.GetReferencedAssemblies().Select(a => a.Name!)
            .Where(n => n.StartsWith("Assistant", StringComparison.Ordinal) || n.StartsWith("VoicePc", StringComparison.Ordinal));
        // Our own bar, and what comes with the engine: the user's words, the microphones, and the events that go from the one to the other.
        Assert.Subset(new HashSet<string> { "Assistant.Bar", "Assistant.Bar.Facts", "Assistant.Engine", "Assistant.Theme", "Assistant.Understand", "Assistant.Speech.VoicePc", "VoicePc.Core", "VoicePc.Feedback" }, ours.ToHashSet());
        Assert.DoesNotContain(typeof(ThemeManager).Assembly.GetReferencedAssemblies(), a => a.Name!.StartsWith("Assistant", StringComparison.Ordinal) || a.Name.StartsWith("VoicePc", StringComparison.Ordinal));
    }
}
