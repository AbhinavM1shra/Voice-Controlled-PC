using System.Windows;
using Assistant.App.ViewModels;

namespace Assistant.App.Dialogs;

/// <summary>Everything others have made that is in the app, and their licences. It is not in the design, which has only the button for it.</summary>
public partial class LicencesView : DialogView
{
    public LicencesView()
    {
        InitializeComponent();
        DataContext = new Shown(Licences.Models, Licences.Libraries, Licences.Texts);
    }

    internal static Size Size => new(720, 760);

    internal sealed record Shown(IReadOnlyList<MadeBy> Models, IReadOnlyList<MadeBy> Libraries, IReadOnlyList<LicenceText> Texts);
}
