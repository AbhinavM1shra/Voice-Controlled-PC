using System.Windows;
using Assistant.App.Engine;

namespace Assistant.App.Dialogs;

/// <summary>Everything that can be said, as the status bar's "What can I say" lists it. It is not in the design.</summary>
public partial class WhatToSayView : DialogView
{
    public WhatToSayView() => InitializeComponent();

    /// <summary>Opens it on top of the window that <paramref name="from"/> is in.</summary>
    internal static void Show(DependencyObject from, IReadOnlyList<SayGroup> groups) =>
        DialogWindow.Show(from, "what-to-say", new WhatToSayView { DataContext = groups }, new Size(640, 760));
}
