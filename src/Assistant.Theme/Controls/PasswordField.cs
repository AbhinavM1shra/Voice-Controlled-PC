using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Assistant.Theme;

/// <summary>
/// A password box with a button that shows or hides what is typed. What is typed stays inside the two boxes in the
/// template: there is no property, event or binding with it, only <see cref="HasText"/>. Both boxes are emptied when the
/// field leaves the screen.
/// </summary>
[TemplatePart(Name = "PART_Hidden", Type = typeof(PasswordBox))]
[TemplatePart(Name = "PART_Shown", Type = typeof(TextBox))]
[TemplatePart(Name = "PART_Show", Type = typeof(ToggleButton))]
public sealed class PasswordField : Control
{
    private static readonly DependencyPropertyKey HasTextKey = DependencyProperty.RegisterReadOnly(
        nameof(HasText), typeof(bool), typeof(PasswordField), new PropertyMetadata(false));

    public static readonly DependencyProperty HasTextProperty = HasTextKey.DependencyProperty;

    private PasswordBox? _hidden;
    private TextBox? _shown;
    private ToggleButton? _show;

    public PasswordField()
    {
        Focusable = false; // the box inside gets the focus
        Unloaded += (_, _) => Clear();
    }

    /// <summary>Something is typed.</summary>
    public bool HasText => (bool)GetValue(HasTextProperty);

    /// <summary>What is typed now. Ask for it only when it is used, and don't keep it.</summary>
    public string Password => _show?.IsChecked == true ? _shown?.Text ?? "" : _hidden?.Password ?? "";

    /// <summary>Empties the field and hides it again.</summary>
    public void Clear()
    {
        _hidden?.Clear();
        _shown?.Clear();
        if (_show is not null) _show.IsChecked = false;
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _hidden = GetTemplateChild("PART_Hidden") as PasswordBox;
        _shown = GetTemplateChild("PART_Shown") as TextBox;
        _show = GetTemplateChild("PART_Show") as ToggleButton;
        if (_hidden is null || _shown is null || _show is null) return;

        _shown.IsUndoEnabled = false; // undo would keep every version of it
        _hidden.PasswordChanged += (_, _) => SetValue(HasTextKey, _hidden.SecurePassword.Length > 0 || _shown.Text.Length > 0);
        _shown.TextChanged += (_, _) => SetValue(HasTextKey, _hidden.SecurePassword.Length > 0 || _shown.Text.Length > 0);
        _show.Checked += (_, _) => Show(true);
        _show.Unchecked += (_, _) => Show(false);
        Show(false);
    }

    // It moves from one box to the other, so it is never in both.
    private void Show(bool show)
    {
        if (_hidden is null || _shown is null || _show is null) return;
        var hadFocus = _hidden.IsKeyboardFocusWithin || _shown.IsKeyboardFocusWithin;
        if (show)
        {
            _shown.Text = _hidden.Password;
            _shown.CaretIndex = _shown.Text.Length;
            _hidden.Clear();
        }
        else if (_shown.Text.Length > 0)
        {
            _hidden.Password = _shown.Text;
            _shown.Clear();
        }
        _hidden.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        _shown.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(_show, show ? "Hide password" : "Show password");
        if (hadFocus) (show ? (UIElement)_shown : _hidden).Focus();
    }
}

/// <summary>
/// The box of a password that the user wants to see. For screen readers and for our own voice control it is still a password box: what
/// is in it is not read out, not dictated into, and not kept in Activity.
/// </summary>
public sealed class ShownPassword : TextBox
{
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer(TextBox owner) : TextBoxAutomationPeer(owner)
    {
        protected override bool IsPasswordCore() => true;

        public override object? GetPattern(PatternInterface pattern) => pattern is PatternInterface.Value or PatternInterface.Text ? null : base.GetPattern(pattern);
    }
}
