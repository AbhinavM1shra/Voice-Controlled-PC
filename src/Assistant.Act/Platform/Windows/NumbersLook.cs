using System.Drawing;

namespace Assistant.Act.Platform.Windows;

/// <summary>
/// How the numbers and the grid look (stage 6 of the new UI, 24 Dec 2026): the console has its own look, and the app the design's
/// (design/ui-v8/commands/12), with its colours for light, dark and high contrast.
/// </summary>
/// <param name="Fill">Behind a number, and the lines of the grid.</param>
/// <param name="Text">The number.</param>
/// <param name="Font">A .ttf file with the font for the numbers; null: Windows' own.</param>
public sealed record NumbersLook(Color Fill, Color Text, byte[]? Font = null);
