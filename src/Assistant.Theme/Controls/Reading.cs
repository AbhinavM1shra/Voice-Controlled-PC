using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace Assistant.Theme;

/// <summary>
/// Words inside the template of one of our controls, such as the title of a card. WPF hides a normal TextBlock there from
/// screen readers and from our own voice commands, because in a button it would only repeat the button's name.
/// </summary>
public sealed class Words : TextBlock
{
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(Words owner) : TextBlockAutomationPeer(owner)
    {
        protected override bool IsControlElementCore() => IsWorthReading();

        protected override bool IsContentElementCore() => IsWorthReading();

        private bool IsWorthReading() => Owner is Words { IsVisible: true, Text.Length: > 0 };
    }
}

/// <summary>
/// Shows something for each item of a list. A plain ItemsControl puts a "data item" around each of them for screen readers,
/// named after the class in the code. This one lets them see only what is on the screen.
/// </summary>
public class Repeater : ItemsControl
{
    protected override AutomationPeer OnCreateAutomationPeer() => new PartPeer(this, AutomationControlType.Group);
}

/// <summary>A Border with a name for screen readers, around things that belong together, such as the side menu.</summary>
public sealed class Part : Border
{
    protected override AutomationPeer OnCreateAutomationPeer() => new PartPeer(this, AutomationControlType.Group);
}

/// <summary>
/// A part of a window for screen readers, such as a page or a card: they say its name when the user comes into it. Without a
/// name they skip it and go on with what is inside.
/// </summary>
public sealed class PartPeer(FrameworkElement owner, AutomationControlType type) : FrameworkElementAutomationPeer(owner)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => type;

    protected override string GetClassNameCore() => Owner.GetType().Name;

    protected override bool IsControlElementCore() => HasName;

    protected override bool IsContentElementCore() => HasName;

    // The step bar is one sentence, and not five names and a number.
    protected override List<AutomationPeer>? GetChildrenCore() => Owner is StepBar ? null : base.GetChildrenCore();

    private bool HasName => AutomationProperties.GetName(Owner).Length > 0;
}

/// <summary>Says something to a screen reader that is on the screen but doesn't get the keyboard, such as a tip.</summary>
public static class Announce
{
    /// <summary>The tests put something else here, to hear it.</summary>
    public static Action<UIElement, string> Say { get; set; } = (element, words) =>
        UIElementAutomationPeer.CreatePeerForElement(element)?.RaiseNotificationEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.ImportantMostRecent, words, "Assistant.App");
}
