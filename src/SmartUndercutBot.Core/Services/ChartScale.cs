namespace SmartUndercutBot.Core.Services;

/// <summary>Round figures for the side of a chart.</summary>
public static class ChartScale
{
    /// <summary>The distance between two marks that puts three or four round ones along this range.</summary>
    public static double Step(double range)
    {
        var rough = range / 3;
        var power = Math.Pow(10, Math.Floor(Math.Log10(rough)));
        return Math.Max(1, (rough / power) switch { <= 1 => 1, <= 2 => 2, <= 2.5 => 2.5, <= 5 => 5, _ => 10 } * power);
    }
}
