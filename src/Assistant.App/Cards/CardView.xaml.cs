using System.Windows.Controls;

namespace Assistant.App.Cards;

/// <summary>A card under the status bar: what is new, or what has to be decided. What it says is in its <see cref="CardViewModel"/>.</summary>
public partial class CardView : UserControl
{
    internal CardView(CardViewModel card)
    {
        InitializeComponent();
        DataContext = card;
    }
}
