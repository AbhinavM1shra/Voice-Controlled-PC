using System.Windows;
using Assistant.App.Engine;

namespace Assistant.App.Dialogs;

/// <summary>
/// Another password, for somebody who knows the one there is. The passwords stay in their fields, so this has no view model. It is
/// not in the design.
/// </summary>
public partial class PasswordView : DialogView
{
    private readonly IProfile _profile;

    internal PasswordView(IProfile profile)
    {
        InitializeComponent();
        _profile = profile;
    }

    internal static Size Size => new(480, 440);

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        Save.IsEnabled = false; // it takes a moment on purpose
        var known = await _profile.SignInAsync(_profile.Id, Old.Password, _profile.StaysSignedIn);
        var why = known != SignIn.Done ? "The password now isn’t right. Check Caps Lock." : await _profile.SetPasswordAsync(New.Password);
        Save.IsEnabled = true;
        Row.SetWhyNot(Why, why ?? "");
        if (why is null) Close();
    }
}
