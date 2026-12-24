using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Assistant.Bar;

/// <summary>The chosen microphone is not there: wait for it, or go on with the PC's own.</summary>
public partial class NoteCard : UserControl
{
    private bool _answered;

    public NoteCard() => InitializeComponent();

    /// <summary>Raised once.</summary>
    public event Action<BarAct>? Pressed;

    /// <param name="microphone">Its name; empty: not known.</param>
    public void ShowMicrophoneGone(string microphone)
    {
        TitleText.Text = microphone.Length > 0 ? $"“{microphone}” isn’t connected" : "Your microphone isn’t connected";
        Text.Text = "You usually use it. Everything else is fine.";
        (Second.Content, Main.Content) = ("Wait for it", "Use this PC’s mic");
        Foot.Text = "Closes by itself and uses this PC’s microphone.";
        AutomationProperties.SetName(this, $"{TitleText.Text}. {Text.Text}");
    }

    private void OnSecond(object sender, RoutedEventArgs e) => Press(BarAct.WaitForMicrophone);

    private void OnMain(object sender, RoutedEventArgs e) => Press(BarAct.UseThisMicrophone);

    private void Press(BarAct act)
    {
        if (_answered) return;
        _answered = true;
        Pressed?.Invoke(act);
    }
}
