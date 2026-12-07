using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace VoicePc.Bar;

/// <summary>A flat button that never takes focus, with hover and "on" states drawn from the theme.</summary>
internal sealed class BarButton
{
    private readonly Theme theme;
    private readonly bool filled;
    private Brush? fill;
    private bool active;
    private bool hover;

    public BarButton(Theme theme, string glyph, string name, Action onClick, double size = 32, double iconSize = 14, double radius = 6, bool filled = false)
    {
        this.theme = theme;
        this.filled = filled;
        Icon = Ui.Icon(theme, glyph, iconSize, theme.Text);
        Button = new Button
        {
            Template = Ui.FlatTemplate(radius),
            Content = Icon,
            Width = size,
            Height = size,
            Focusable = false,
            IsTabStop = false,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = name,
        };
        AutomationProperties.SetName(Button, name);
        Button.Click += (_, _) => onClick();
        Button.MouseEnter += (_, _) => { hover = true; Paint(); };
        Button.MouseLeave += (_, _) => { hover = false; Paint(); };
    }

    public Button Button { get; }

    public TextBlock Icon { get; }

    /// <summary>For toggles: drawn as selected while true.</summary>
    public bool Active
    {
        get => active;
        set
        {
            if (active != value)
            {
                active = value;
                Paint();
            }
        }
    }

    /// <summary>For filled buttons (the microphone): the fill, which hover only lightens.</summary>
    public Brush? Fill
    {
        get => fill;
        set
        {
            if (!ReferenceEquals(fill, value))
            {
                fill = value;
                Paint();
            }
        }
    }

    public void SetName(string name)
    {
        if (!Equals(Button.ToolTip, name))
        {
            Button.ToolTip = name;
            AutomationProperties.SetName(Button, name);
        }
    }

    private void Paint()
    {
        if (filled)
        {
            Button.Background = fill ?? theme.Subtle;
            Button.Opacity = hover ? 0.85 : 1;
        }
        else
        {
            Button.Background = active ? theme.Selected : hover ? theme.Hover : Brushes.Transparent;
        }
    }
}

/// <summary>Small factories for the bar's elements.</summary>
internal static class Ui
{
    private static readonly Dictionary<double, ControlTemplate> Templates = [];

    /// <summary>A button template with no chrome: a rounded border around the content, painted by Background.</summary>
    public static ControlTemplate FlatTemplate(double radius)
    {
        if (Templates.TryGetValue(radius, out var cached))
        {
            return cached;
        }
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        template.Seal();
        Templates[radius] = template;
        return template;
    }

    public static TextBlock Text(Theme theme, string text, double size, Brush brush, FontWeight? weight = null) => new()
    {
        Text = text,
        FontFamily = theme.Font,
        FontSize = size,
        Foreground = brush,
        FontWeight = weight ?? FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    public static TextBlock Icon(Theme theme, string glyph, double size, Brush brush) => new()
    {
        Text = glyph,
        FontFamily = theme.Icons,
        FontSize = size,
        Foreground = brush,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    /// <summary>A small label: "NOW", "NEXT", "PREVIEW".</summary>
    public static TextBlock Label(Theme theme, string text) => new()
    {
        Text = text,
        FontFamily = theme.Font,
        FontSize = 10,
        FontWeight = FontWeights.SemiBold,
        Foreground = theme.TextTertiary,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 1, 6, 0),
    };

    /// <summary>A rounded chip holding a short text (a command inside the caption, the decision).</summary>
    public static Border Chip(Theme theme, string text, Brush background, Brush foreground, double size)
    {
        return new Border
        {
            Background = background,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 0, 6, 1),
            Margin = new Thickness(1, 0, 1, 0),
            Child = new TextBlock
            {
                Text = text,
                FontFamily = theme.Font,
                FontSize = size,
                FontWeight = FontWeights.SemiBold,
                Foreground = foreground,
            },
        };
    }
}
