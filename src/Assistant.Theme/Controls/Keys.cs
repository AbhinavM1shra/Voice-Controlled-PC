using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Assistant.Theme;

/// <summary>What the arrow keys do in a group of radio buttons.</summary>
public enum ArrowKeys
{
    /// <summary>What WPF does by itself.</summary>
    None,

    /// <summary>They go to the next one. Enter or the space bar chooses it: for the side menu, where choosing opens a page.</summary>
    Move,

    /// <summary>They choose the next one right away, as in Windows itself.</summary>
    Choose,
}

/// <summary>What WPF leaves out for people who use the keyboard.</summary>
public static class Keys
{
    /// <summary>For the element around a group of radio buttons. Tab goes to the selected one (see their styles), the arrow keys to the others.</summary>
    public static readonly DependencyProperty ArrowsProperty = DependencyProperty.RegisterAttached("Arrows", typeof(ArrowKeys), typeof(Keys), new PropertyMetadata(ArrowKeys.None, (o, e) =>
    {
        if (o is not UIElement group) return;
        group.PreviewKeyDown -= OnGroupKey;
        if ((ArrowKeys)e.NewValue != ArrowKeys.None) group.PreviewKeyDown += OnGroupKey;
    }));

    /// <summary>
    /// For a button that removes its own row from a list. The keyboard stays at the same place in the list, on the next
    /// row's button. Without this it would be nowhere, and Tab would start again at the top of the window.
    /// </summary>
    public static readonly DependencyProperty KeepsPlaceProperty = DependencyProperty.RegisterAttached("KeepsPlace", typeof(bool), typeof(Keys), new PropertyMetadata(false, (o, e) =>
    {
        if (o is not ButtonBase button) return;
        button.Click -= OnRemoving;
        if ((bool)e.NewValue) button.Click += OnRemoving;
    }));

    /// <summary>
    /// What Enter does in a text box, such as adding the word in it. When the command can't run, Enter goes on to the main
    /// button of the window. (A KeyBinding would always stop it.)
    /// </summary>
    public static readonly DependencyProperty EnterProperty = DependencyProperty.RegisterAttached("Enter", typeof(ICommand), typeof(Keys), new PropertyMetadata(null, (o, e) =>
    {
        if (o is not UIElement box) return;
        box.KeyDown -= OnEnter;
        if (e.NewValue is not null) box.KeyDown += OnEnter;
    }));

    public static ICommand? GetEnter(DependencyObject o) => (ICommand?)o.GetValue(EnterProperty);
    public static void SetEnter(DependencyObject o, ICommand? value) => o.SetValue(EnterProperty, value);

    public static ArrowKeys GetArrows(DependencyObject o) => (ArrowKeys)o.GetValue(ArrowsProperty);
    public static void SetArrows(DependencyObject o, ArrowKeys value) => o.SetValue(ArrowsProperty, value);

    public static bool GetKeepsPlace(DependencyObject o) => (bool)o.GetValue(KeepsPlaceProperty);
    public static void SetKeepsPlace(DependencyObject o, bool value) => o.SetValue(KeepsPlaceProperty, value);

    /// <summary>The first control that Tab would reach inside something, in reading order.</summary>
    /// <param name="fits">Leaves some out.</param>
    public static UIElement? First(DependencyObject? inside, Func<UIElement, bool>? fits = null) =>
        inside is null ? null : All<UIElement>(inside).FirstOrDefault(e => e is { Focusable: true, IsEnabled: true } && KeyboardNavigation.GetIsTabStop(e) && IsPlace(e) && (fits?.Invoke(e) ?? true));

    // A tab opens when it gets the keyboard, so only the open one counts.
    private static bool IsPlace(UIElement e) => e is not (ScrollViewer or TabItem { IsSelected: false });

    /// <summary>Gives the keyboard to a control. In a window that is not in front it only remembers it: it must not come to the front by itself.</summary>
    public static void GoTo(UIElement? control)
    {
        if (control is null) return;
        if (Window.GetWindow(control) is { IsActive: true }) Keyboard.Focus(control);
        else FocusManager.SetFocusedElement(FocusManager.GetFocusScope(control), control);
    }

    private static void OnEnter(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || GetEnter((DependencyObject)sender) is not { } command || !command.CanExecute(null)) return;
        command.Execute(null);
        e.Handled = true;
    }

    private static void OnGroupKey(object sender, KeyEventArgs e)
    {
        var step = e.Key switch
        {
            Key.Down or Key.Right => 1,
            Key.Up or Key.Left => -1,
            _ => 0,
        };
        if (step == 0 && e.Key is not (Key.Home or Key.End)) return;
        var group = (UIElement)sender;
        var buttons = All<RadioButton>(group).Where(b => b.IsEnabled).ToList();
        var now = buttons.FindIndex(b => b.IsKeyboardFocused);
        if (now < 0) return;
        var next = buttons[step == 0 ? (e.Key == Key.Home ? 0 : buttons.Count - 1) : (now + step + buttons.Count) % buttons.Count];
        next.Focus();
        if (GetArrows(group) == ArrowKeys.Choose) next.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        e.Handled = true;
    }

    private static void OnRemoving(object sender, RoutedEventArgs e)
    {
        var button = (ButtonBase)sender;
        DependencyObject? row = button, parent = VisualTreeHelper.GetParent(button);
        ItemsControl? list = null;
        while (parent is not null && (list = ItemsControl.ItemsControlFromItemContainer(row)) is null) (row, parent) = (parent, VisualTreeHelper.GetParent(parent));
        if (list is null) return;
        var place = list.ItemContainerGenerator.IndexFromContainer(row);
        // First the row has to be gone, and the list drawn again.
        button.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (list.Items.Count == 0) list.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            else if (list.ItemContainerGenerator.ContainerFromIndex(Math.Min(place, list.Items.Count - 1)) is { } next) GoTo(First(next, GetKeepsPlace));
        });
    }

    // Everything visible of a kind, from top to bottom.
    private static IEnumerable<T> All<T>(DependencyObject inside) where T : UIElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(inside); i++)
        {
            var child = VisualTreeHelper.GetChild(inside, i);
            if (child is UIElement { Visibility: not Visibility.Visible }) continue;
            if (child is T found) yield return found;
            foreach (var deeper in All<T>(child)) yield return deeper;
        }
    }
}
