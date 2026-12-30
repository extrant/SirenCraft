using SirenCraft.Core;
namespace SirenCraft.Solver;

/// <summary>Distribution of remaining quality gains, in units of two base quality.
/// Averaged over the next condition. Never used for feasibility decisions.</summary>
public sealed class GainDistribution
{
    public const int Inputs = 14, Hidden = 24, Bins = 13;
    public const int Offset = Hidden * Inputs, Size = Offset + Bins * (Hidden + 1);
    private readonly double[] weights;
    public GainDistribution(double[] parameters)
    {
        if (parameters.Length != Size || parameters.Any(x => !double.IsFinite(x) || Math.Abs(x) > 100))
            throw new ArgumentException("Invalid gain model");
        weights = (double[])parameters.Clone();
    }
    public static GainDistribution Load(string path) => new(System.Text.Json.JsonSerializer.Deserialize<double[]>(File.ReadAllText(path))!);
    public static void Encode(Span<double> f, double fill, int cp, int durability, int iq, int innovation,
        int strides, int manipulation, int waste, bool perfection, int expedience, double seconds)
    {
        f[0] = 1; f[1] = fill; f[2] = cp / 100.0; f[3] = durability / 40.0; f[4] = iq * .1;
        f[5] = innovation * .25; f[6] = strides / 3.0; f[7] = manipulation / 6.0; f[8] = waste / 4.0;
        f[9] = perfection ? 1 : 0; f[10] = expedience > 0 ? 1 : 0; f[11] = Math.Clamp(seconds / 25, 0, 1);
        f[12] = cp >= 24 && iq > 0 ? 1 : 0; f[13] = durability > 10 ? 1 : 0;
    }
    public static void Forward(ReadOnlySpan<double> w, ReadOnlySpan<double> f, Span<double> h, Span<double> p)
    {
        for (int i = 0; i < Hidden; i++)
        {
            double z = 0;
            for (int j = 0; j < Inputs; j++) z += w[i * Inputs + j] * f[j];
            h[i] = Math.Tanh(z);
        }
        double max = double.NegativeInfinity;
        for (int k = 0; k < Bins; k++)
        {
            int b = Offset + k * (Hidden + 1);
            double z = w[b];
            for (int j = 0; j < Hidden; j++) z += w[b + 1 + j] * h[j];
            p[k] = z; max = Math.Max(z, max);
        }
        double sum = 0;
        for (int k = 0; k < Bins; k++) sum += p[k] = Math.Exp(p[k] - max);
        for (int k = 0; k < Bins; k++) p[k] /= sum;
    }
    internal double Estimate(CraftSpec s, CraftState x, double seconds, double risk)
    {
        Span<double> f = stackalloc double[Inputs], h = stackalloc double[Hidden], p = stackalloc double[Bins];
        Encode(f, x.Quality / (double)s.MaxQuality, x.CP, x.Durability, x.InnerQuiet, x.Innovation, x.GreatStrides,
            x.Manipulation, x.WasteNot, x.TrainedPerfectionReady || x.TrainedPerfectionActive, x.Expedience, seconds);
        Forward(weights, f, h, p);
        double mean = 0, tail = 0, left = .2;
        for (int k = 0; k < Bins; k++)
        {
            double v = CraftFactory.HqPercent(Math.Min(s.MaxQuality, x.Quality + k * 2 * s.BaseQuality), s.MaxQuality);
            mean += v * p[k];
            double mass = Math.Min(left, p[k]); left -= mass; tail += 5 * mass * v;
        }
        return mean + risk * (tail - mean);
    }
}
