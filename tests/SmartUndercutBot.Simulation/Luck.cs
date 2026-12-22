namespace SmartUndercutBot.Simulation;

/// <summary>
/// Random numbers without a sequence: each draw depends only on the seed and on what it is
/// for. Two versions of the trader therefore meet the same buyers, the same competitors
/// and the same cheap lots, whatever either of them did before.
/// </summary>
internal static class Luck
{
    public static ulong Key(ulong seed, int stream, long a, long b = 0, long c = 0) =>
        Mix(Mix(Mix(Mix(seed + (ulong)stream * 0x9E3779B97F4A7C15UL) ^ (ulong)a) ^ (ulong)b) ^ (ulong)c);

    public static ulong Mix(ulong x)
    {
        x += 0x9E3779B97F4A7C15UL;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
        return x ^ (x >> 31);
    }

    /// <summary>Between 0 and 1, never exactly either.</summary>
    public static double Uniform(ulong key) => ((key >> 12) + 0.5) / (1UL << 52);

    public static double Normal(ulong key) =>
        Math.Sqrt(-2 * Math.Log(Uniform(key))) * Math.Cos(2 * Math.PI * Uniform(Mix(key)));

    public static double Gumbel(ulong key) => -Math.Log(-Math.Log(Uniform(key)));

    public static double Exponential(ulong key, double mean) => -mean * Math.Log(Uniform(key));

    /// <summary>How many of something that happens this often on average.</summary>
    public static int Poisson(ulong key, double mean)
    {
        if (mean <= 0)
            return 0;
        if (mean > 30)
            return Math.Max(0, (int)Math.Round(mean + Math.Sqrt(mean) * Normal(key)));
        var u = Uniform(key);
        var p = Math.Exp(-mean);
        var sum = p;
        var n = 0;
        while (u > sum && n < 200)
        {
            n++;
            p *= mean / n;
            sum += p;
        }
        return n;
    }
}

/// <summary>A spread of quantities and how often each occurs.</summary>
public sealed class SizeMix
{
    private readonly (int Units, double Upto)[] steps;

    public SizeMix(params (int Units, double Weight)[] mix)
    {
        var total = mix.Sum(x => x.Weight);
        var sum = 0d;
        steps = mix.Select(x => (x.Units, sum += x.Weight / total)).ToArray();
        Mean = mix.Sum(x => x.Units * x.Weight) / total;
    }

    public double Mean { get; }

    public int Draw(double uniform)
    {
        foreach (var (units, upto) in steps)
            if (uniform <= upto)
                return units;
        return steps[^1].Units;
    }

    /// <summary>The same mix with every quantity multiplied, kept within what one listing holds.</summary>
    public SizeMix Scaled(double factor)
    {
        var previous = 0d;
        return new(steps.Select(x =>
        {
            var weight = x.Upto - previous;
            previous = x.Upto;
            return (Math.Clamp((int)Math.Round(x.Units * factor), 1, 99), weight);
        }).ToArray());
    }
}
