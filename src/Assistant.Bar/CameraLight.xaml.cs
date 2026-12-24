using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Assistant.Bar;

/// <summary>Says that the camera is on. It is there also when the bar is hidden and when all windows of the app are closed, and no setting hides it.</summary>
public partial class CameraLight : UserControl
{
    private readonly DispatcherTimer _offer;

    public CameraLight()
    {
        InitializeComponent();
        _offer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(6) };
        _offer.Tick += (_, _) => Close();
        Unloaded += (_, _) => _offer.Stop();
    }

    /// <summary>The user wants the camera off.</summary>
    public event Action? OffAsked;

    /// <summary>Takes the offer away again.</summary>
    public void Close()
    {
        _offer.Stop();
        Offer.Visibility = Visibility.Collapsed;
    }

    private void OnLight(object sender, RoutedEventArgs e)
    {
        if (Offer.Visibility == Visibility.Visible)
        {
            Close();
            return;
        }
        Offer.Visibility = Visibility.Visible;
        _offer.Start();
    }

    private void OnOff(object sender, RoutedEventArgs e)
    {
        Close();
        OffAsked?.Invoke();
    }
}
