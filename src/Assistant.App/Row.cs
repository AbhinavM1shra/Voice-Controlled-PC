using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Assistant.Theme;

namespace Assistant.App;

/// <summary>For the row of a setting that needs a moment before it can be changed again.</summary>
internal static class Row
{
    /// <summary><c>app:Row.Says="{Binding IgnoreOthers.Says}"</c> on a row: these words are there in place of its small text, while there are any.</summary>
    public static readonly DependencyProperty SaysProperty = DependencyProperty.RegisterAttached("Says", typeof(string), typeof(Row), new PropertyMetadata("", (o, e) =>
    {
        if (o is not SettingsRow row) return;
        if ((string?)e.OldValue is null or "")
        {
            row.SetValue(OwnHelpProperty, row.Help);
            row.SetValue(HelpBindingProperty, BindingOperations.GetBindingBase(row, SettingsRow.HelpProperty));
        }
        var words = (string?)e.NewValue ?? "";
        // Other words take the place of a binding, so afterwards it has to be put back: the small text can be another one by now.
        if (words.Length > 0) row.Help = words;
        else if (row.GetValue(HelpBindingProperty) is BindingBase own) BindingOperations.SetBinding(row, SettingsRow.HelpProperty, own);
        else row.Help = (string)row.GetValue(OwnHelpProperty);
        // It is news: a screen reader does not look there by itself.
        if (words.Length > 0 && row.IsVisible) Announce.Say(row, words);
    }));

    /// <summary>
    /// <c>app:Row.CanChange="{Binding IgnoreOthers.CanChange}"</c> on its control. It is turned off meanwhile, and gets the keyboard
    /// back afterwards when it had it, so that nobody has to look for it again.
    /// </summary>
    public static readonly DependencyProperty CanChangeProperty = DependencyProperty.RegisterAttached("CanChange", typeof(bool), typeof(Row), new PropertyMetadata(true, (o, e) =>
    {
        if (o is not UIElement control) return;
        if (e.NewValue is false)
        {
            control.SetValue(HadKeyboardProperty, control.IsKeyboardFocusWithin);
            control.IsEnabled = false;
            return;
        }
        control.IsEnabled = true;
        if (!(bool)control.GetValue(HadKeyboardProperty)) return;
        control.Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            // Not when the user has gone on to something else.
            if (Keyboard.FocusedElement is null or Window && control.IsVisible) control.Focus();
        });
    }));

    /// <summary><c>app:Row.IsThere="{Binding HasNew}"</c> on anything: false takes it away, with its space.</summary>
    public static readonly DependencyProperty IsThereProperty = DependencyProperty.RegisterAttached("IsThere", typeof(bool), typeof(Row), new PropertyMetadata(true, (o, e) =>
    {
        if (o is UIElement part) part.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed;
    }));

    public static bool GetIsThere(DependencyObject o) => (bool)o.GetValue(IsThereProperty);
    public static void SetIsThere(DependencyObject o, bool value) => o.SetValue(IsThereProperty, value);

    /// <summary><c>app:Row.With="{Binding Current.Main}"</c> on a button with these words: without any it is not there.</summary>
    public static readonly DependencyProperty WithProperty = DependencyProperty.RegisterAttached("With", typeof(object), typeof(Row), new PropertyMetadata("", (o, e) =>
    {
        if (o is UIElement part) part.Visibility = e.NewValue is null ? Visibility.Collapsed : Visibility.Visible;
    }));

    public static object? GetWith(DependencyObject o) => o.GetValue(WithProperty);
    public static void SetWith(DependencyObject o, object? value) => o.SetValue(WithProperty, value);

    /// <summary>
    /// <c>app:Row.WhyNot="{Binding WhyNot}"</c> on a note under a box: the reason why something typed was not taken. It is only
    /// there while there is one, and a screen reader says it.
    /// </summary>
    public static readonly DependencyProperty WhyNotProperty = DependencyProperty.RegisterAttached("WhyNot", typeof(string), typeof(Row), new PropertyMetadata(null, (o, e) =>
    {
        if (o is not Note note) return;
        note.Text = (string?)e.NewValue ?? "";
        note.Visibility = note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (note.Text.Length > 0 && note.IsLoaded) Announce.Say(note, note.Text);
    }));

    public static string? GetWhyNot(DependencyObject o) => (string?)o.GetValue(WhyNotProperty);
    public static void SetWhyNot(DependencyObject o, string? value) => o.SetValue(WhyNotProperty, value);

    private static readonly DependencyProperty OwnHelpProperty = DependencyProperty.RegisterAttached("OwnHelp", typeof(string), typeof(Row), new PropertyMetadata(""));

    private static readonly DependencyProperty HelpBindingProperty = DependencyProperty.RegisterAttached("HelpBinding", typeof(BindingBase), typeof(Row));

    private static readonly DependencyProperty HadKeyboardProperty = DependencyProperty.RegisterAttached("HadKeyboard", typeof(bool), typeof(Row), new PropertyMetadata(false));

    /// <summary>Changes the row's own small text, also while other words are in its place.</summary>
    public static void SetHelp(SettingsRow row, string help)
    {
        if (GetSays(row).Length > 0) row.SetValue(OwnHelpProperty, help);
        else row.Help = help;
    }

    public static string GetSays(DependencyObject o) => (string)o.GetValue(SaysProperty);
    public static void SetSays(DependencyObject o, string value) => o.SetValue(SaysProperty, value);

    public static bool GetCanChange(DependencyObject o) => (bool)o.GetValue(CanChangeProperty);
    public static void SetCanChange(DependencyObject o, bool value) => o.SetValue(CanChangeProperty, value);
}
