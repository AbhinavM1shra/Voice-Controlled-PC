using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Assistant.Theme;

/// <summary>An icon from Icons.xaml. It takes the colour of the text around it unless it gets its own.</summary>
public sealed class Icon : Control
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data), typeof(Geometry), typeof(Icon));

    public Geometry? Data
    {
        get => (Geometry?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    // Only an icon that says something the words next to it don't say has a name.
    protected override AutomationPeer OnCreateAutomationPeer() => new PartPeer(this, AutomationControlType.Image);
}

/// <summary>The app's mark: a microphone on the main colour. The style "AppMark.Small" is for the title bar.</summary>
public sealed class AppMark : Control;

/// <summary>A white rounded box, with or without a title.</summary>
public sealed class Card : ContentControl
{
    public static readonly DependencyProperty ShadowProperty = DependencyProperty.Register(nameof(Shadow), typeof(System.Windows.Media.Effects.Effect), typeof(Card));

    public System.Windows.Media.Effects.Effect? Shadow
    {
        get => (System.Windows.Media.Effects.Effect?)GetValue(ShadowProperty);
        set => SetValue(ShadowProperty, value);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new PartPeer(this, AutomationControlType.Group);

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(Card));

    public string? Title
    {
        get => (string?)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }
}

/// <summary>
/// One setting: a title, a small text under it and its control at the right. The control gets the title as its name for
/// screen readers and voice commands, and the small text as its help text. Search finds these two texts.
/// </summary>
public sealed class SettingsRow : ContentControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(SettingsRow),
        new PropertyMetadata("", (o, e) => Ui.SetRowTitle(o, (string?)e.NewValue ?? "")));

    public static readonly DependencyProperty HelpProperty = DependencyProperty.Register(
        nameof(Help), typeof(string), typeof(SettingsRow),
        new PropertyMetadata("", (o, e) => Ui.SetRowHelp(o, (string?)e.NewValue ?? "")));

    public static readonly DependencyProperty LeadProperty = DependencyProperty.Register(
        nameof(Lead), typeof(object), typeof(SettingsRow), new PropertyMetadata(null, (o, e) => ((SettingsRow)o).OnLeadChanged(e)));

    /// <summary>Something before the words, such as a tick box or an app's tile.</summary>
    public object? Lead
    {
        get => GetValue(LeadProperty);
        set => SetValue(LeadProperty, value);
    }

    private static readonly DependencyPropertyKey HasLeadKey = DependencyProperty.RegisterReadOnly(nameof(HasLead), typeof(bool), typeof(SettingsRow), new PropertyMetadata(false));

    public static readonly DependencyProperty HasLeadProperty = HasLeadKey.DependencyProperty;

    public bool HasLead => (bool)GetValue(HasLeadProperty);

    protected override System.Collections.IEnumerator LogicalChildren
    {
        get
        {
            if (Lead is not null) yield return Lead;
            for (var others = base.LogicalChildren; others is not null && others.MoveNext();) yield return others.Current;
        }
    }

    // A child of the row, so that it gets the row's data and its title.
    private void OnLeadChanged(DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is not null) RemoveLogicalChild(e.OldValue);
        if (e.NewValue is not null) AddLogicalChild(e.NewValue);
        SetValue(HasLeadKey, e.NewValue is not null);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Help
    {
        get => (string)GetValue(HelpProperty);
        set => SetValue(HelpProperty, value);
    }
}

/// <summary>The large coloured box at the top of Home.</summary>
public sealed class Banner : ContentControl;

/// <summary>The first letter of a person's name in a large circle.</summary>
public sealed class Avatar : ContentControl;

/// <summary>The first letter of an app on the app's own colour (Background).</summary>
public sealed class AppTile : ContentControl;

/// <summary>Something to say, and what it does.</summary>
public sealed class Idea : Control
{
    public static readonly DependencyProperty SayProperty = DependencyProperty.Register(nameof(Say), typeof(string), typeof(Idea), new PropertyMetadata(""));

    public static readonly DependencyProperty DoesProperty = DependencyProperty.Register(nameof(Does), typeof(string), typeof(Idea), new PropertyMetadata(""));

    public string Say
    {
        get => (string)GetValue(SayProperty);
        set => SetValue(SayProperty, value);
    }

    public string Does
    {
        get => (string)GetValue(DoesProperty);
        set => SetValue(DoesProperty, value);
    }
}

public enum ChipKind
{
    Neutral,
    Primary,
}

/// <summary>A few words in a small coloured pill.</summary>
public sealed class Chip : ContentControl
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(ChipKind), typeof(Chip));

    public ChipKind Kind
    {
        get => (ChipKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }
}

/// <summary>A word the user added, with a ✕ that removes it. The ✕ is called "Remove" and the word.</summary>
public sealed class RemovableChip : ContentControl
{
    public static readonly DependencyProperty RemoveCommandProperty = DependencyProperty.Register(nameof(RemoveCommand), typeof(ICommand), typeof(RemovableChip));

    public static readonly DependencyProperty RemoveParameterProperty = DependencyProperty.Register(nameof(RemoveParameter), typeof(object), typeof(RemovableChip));

    public ICommand? RemoveCommand
    {
        get => (ICommand?)GetValue(RemoveCommandProperty);
        set => SetValue(RemoveCommandProperty, value);
    }

    public object? RemoveParameter
    {
        get => GetValue(RemoveParameterProperty);
        set => SetValue(RemoveParameterProperty, value);
    }
}

public enum NoteKind
{
    Info,
    Error,
}

/// <summary>A message inside a page: something to know, or something that went wrong.</summary>
public sealed class Note : Control
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(Note));

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(NoteKind), typeof(Note));

    public string? Text
    {
        get => (string?)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public NoteKind Kind
    {
        get => (NoteKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }
}

/// <summary>A picture of a key, such as Esc.</summary>
public sealed class KeyCap : ContentControl;

/// <summary>The number on a button when the user says "show numbers".</summary>
public sealed class NumberLabel : ContentControl;
