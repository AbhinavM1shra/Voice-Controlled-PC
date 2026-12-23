using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace Assistant.Theme;

public enum StepState
{
    Done,
    Now,
    Later,
}

/// <summary>One step as the step bar draws it. The line on each side is coloured up to the step the user is on.</summary>
public sealed record Step(string Name, int Number, StepState State, bool HasLeft, bool LeftDone, bool HasRight, bool RightDone);

/// <summary>Where the user is in set-up: dots with a line between them and the step's name below.</summary>
public sealed class StepBar : Control
{
    public static readonly DependencyProperty NamesProperty = DependencyProperty.Register(
        nameof(Names), typeof(IReadOnlyList<string>), typeof(StepBar), new PropertyMetadata(null, Update));

    public static readonly DependencyProperty CurrentProperty = DependencyProperty.Register(
        nameof(Current), typeof(int), typeof(StepBar), new PropertyMetadata(0, Update));

    private static readonly DependencyPropertyKey StepsKey = DependencyProperty.RegisterReadOnly(
        nameof(Steps), typeof(IReadOnlyList<Step>), typeof(StepBar), new PropertyMetadata(null));

    public static readonly DependencyProperty StepsProperty = StepsKey.DependencyProperty;

    public IReadOnlyList<string>? Names
    {
        get => (IReadOnlyList<string>?)GetValue(NamesProperty);
        set => SetValue(NamesProperty, value);
    }

    /// <summary>The step the user is on, from 0.</summary>
    public int Current
    {
        get => (int)GetValue(CurrentProperty);
        set => SetValue(CurrentProperty, value);
    }

    public IReadOnlyList<Step>? Steps => (IReadOnlyList<Step>?)GetValue(StepsProperty);

    protected override AutomationPeer OnCreateAutomationPeer() => new PartPeer(this, AutomationControlType.Text);

    private static void Update(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        var bar = (StepBar)o;
        var (names, now) = (bar.Names ?? [], bar.Current);
        bar.SetValue(StepsKey, names.Select((name, i) => new Step(
            name, i + 1,
            i < now ? StepState.Done : i == now ? StepState.Now : StepState.Later,
            HasLeft: i > 0, LeftDone: i <= now,
            HasRight: i < names.Count - 1, RightDone: i < now)).ToArray());
        if (now >= 0 && now < names.Count) AutomationProperties.SetName(bar, $"Step {now + 1} of {names.Count}, {names[now]}");
    }
}
