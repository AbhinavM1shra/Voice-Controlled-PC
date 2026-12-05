namespace Assistant.Understand;

/// <summary>Score arithmetic: rounded to 4 places so 0.93 x 1.0 prints as 0.93.</summary>
internal static class Score
{
    private const double Epsilon = 1e-9;

    public static double Round(double value) => Math.Round(value, 4, MidpointRounding.AwayFromZero);

    public static bool AtLeast(double value, double threshold) => value >= threshold - Epsilon;

    public static bool AtMost(double value, double limit) => value <= limit + Epsilon;
}
