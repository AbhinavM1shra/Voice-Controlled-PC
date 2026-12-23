using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Interop;
using System.Windows.Threading;
using Assistant.Voice;

namespace Assistant.App.Engine;

/// <summary>
/// Reads one of our windows for the engine, the way UI Automation sees it but in one go on the window's thread. UI Automation
/// asks for every property by itself and waits for that thread each time, which takes many times longer.
/// </summary>
internal static class OwnWindowReader
{
    /// <summary>The engine waits this long at most; then it uses UI Automation, which has limits of its own.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromMilliseconds(500);

    /// <summary>For the engine, on one of its threads. Null: not one of our windows, or it can't be read this way now.</summary>
    /// <param name="ours">The thread of our windows.</param>
    public static WindowControl? Read(Dispatcher ours, nint window)
    {
        // In front of everything else that waits for that thread, but it never interrupts anything.
        var reading = ours.InvokeAsync(() => Read(window), DispatcherPriority.Send);
        try
        {
            if (reading.Wait(Longest) == DispatcherOperationStatus.Completed) return reading.Result;
        }
        catch (Exception e) when (e is AggregateException or InvalidOperationException or TaskCanceledException)
        {
            // A control that is just going away. UI Automation can take over.
        }
        reading.Abort();
        return null;
    }

    /// <summary>The same on the window's own thread.</summary>
    internal static WindowControl? Read(nint window)
    {
        if (window == 0 || HwndSource.FromHwnd(window)?.RootVisual is not Window root) return null;
        // The list of a drop-down or of the search is a window of its own. UI Automation puts those together.
        if (PresentationSource.CurrentSources.OfType<HwndSource>().Any(s => s.RootVisual is FrameworkElement { IsVisible: true, Parent: System.Windows.Controls.Primitives.Popup })) return null;
        return UIElementAutomationPeer.CreatePeerForElement(root) is { } peer ? Read(peer, 0) : null;
    }

    private static WindowControl Read(AutomationPeer peer, int depth)
    {
        var rect = peer.GetBoundingRectangle();
        var toggle = peer.GetPattern(PatternInterface.Toggle) as IToggleProvider;
        var expand = peer.GetPattern(PatternInterface.ExpandCollapse) as IExpandCollapseProvider;
        var item = peer.GetPattern(PatternInterface.SelectionItem) as ISelectionItemProvider;
        var range = peer.GetPattern(PatternInterface.RangeValue) as IRangeValueProvider;
        var value = peer.GetPattern(PatternInterface.Value) as IValueProvider;
        var isPassword = peer.IsPassword();
        return new WindowControl(peer.GetName() ?? "", peer.GetAutomationControlType().ToString(), peer.GetAutomationId() ?? "",
            rect.IsEmpty ? default : ((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height),
            Has(PatternInterface.Invoke, WindowPatterns.Invoke) | (toggle is null ? 0 : WindowPatterns.Toggle) | (expand is null ? 0 : WindowPatterns.ExpandCollapse)
                | (value is null ? 0 : WindowPatterns.Value) | Has(PatternInterface.Scroll, WindowPatterns.Scroll) | (item is null ? 0 : WindowPatterns.SelectionItem)
                | Has(PatternInterface.Window, WindowPatterns.Window) | (range is null ? 0 : WindowPatterns.RangeValue),
            peer.IsEnabled(), peer.IsOffscreen(), isPassword,
            depth > 40 ? [] : [.. (peer.GetChildren() ?? []).Select(child => Read(child, depth + 1))])
        {
            Toggled = toggle?.ToggleState switch { ToggleState.On => true, ToggleState.Off => false, _ => null },
            Expanded = expand?.ExpandCollapseState switch { ExpandCollapseState.Expanded => true, ExpandCollapseState.Collapsed => false, _ => null },
            Selected = item?.IsSelected,
            Range = range?.Value,
            // WPF gives no password away either; this doesn't even ask.
            Value = isPassword ? null : value?.Value,
        };

        WindowPatterns Has(PatternInterface pattern, WindowPatterns flag) => peer.GetPattern(pattern) is null ? WindowPatterns.None : flag;
    }
}
