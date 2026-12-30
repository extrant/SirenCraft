using SirenCraft.Core;
using System.Text.Json;
namespace SirenCraft.Solver;

// Shared representation, three logits for remaining duration and three
// conditional returns. Only the trainer sees realized remaining steps.
public sealed class HorizonModel
{
    internal const int N = 37, H = 32, K = 6, B = N * H, Size = B + (H + 1) * K;
    readonly double[] weights;
    internal HorizonModel(double[] w)
    {
        if (w.Length != Size || w.Any(x => !double.IsFinite(x) || Math.Abs(x) > 100)) throw new InvalidDataException();
        weights = (double[])w.Clone();
    }
    public static HorizonModel Load(string path) => new(JsonSerializer.Deserialize<double[]>(File.ReadAllText(path)) ?? []);
    internal static void GradeFeatures(CraftSpec s, CraftState x, int target, Span<double> f)
    {
        AzModel.Encode(s, x, 60000, f);
        f[1] = (target - x.Quality) / (double)s.BaseQuality / 40;
        f[2] = x.Quality / (double)target;
        f[3] = (s.MaxProgress - x.Progress) / (double)s.BaseProgress / 30;
        f[4] = x.CP / 600d; f[5] = x.Durability / 60d;
        f[12] = target / (double)s.BaseQuality / 80;
        f[23] = s.Level / 100d;
    }
    internal static void Forward(double[] w, ReadOnlySpan<double> f, Span<double> h, Span<double> y, bool grade)
    {
        for (int j = 0; j < H; j++)
        {
            double v = 0;
            for (int k = 0; k < N; k++) v += w[j * N + k] * f[k];
            h[j] = Math.Tanh(v);
        }
        for (int i = 0; i < (grade ? 1 : K); i++)
        {
            int b = B + i * (H + 1);
            double v = w[b + H];
            for (int j = 0; j < H; j++) v += h[j] * w[b + j];
            y[i] = v;
        }
        if (grade) { y[0] = 1 / (1 + Math.Exp(-y[0])); return; }
        double max = Math.Max(y[0], Math.Max(y[1], y[2])), sum = 0;
        for (int i = 0; i < 3; i++) sum += y[i] = Math.Exp(y[i] - max);
        for (int i = 0; i < 3; i++) y[i] /= sum;
    }
    internal static double Mean(ReadOnlySpan<double> y, double now)
    {
        double expectation = 0;
        for (int i = 0; i < 3; i++) expectation += y[i] * Math.Clamp(now + 40 * y[i + 3], now, 100);
        return expectation;
    }
    internal double Forecast(CraftSpec s, CraftState x, int ms, out double longChance)
    {
        double now = CraftFactory.HqPercent(x.Quality, s.MaxQuality);
        longChance = 0;
        if (x.Progress >= s.MaxProgress || now >= 100 || ms <= 0) return now;
        Span<double> f = stackalloc double[N], h = stackalloc double[H], y = stackalloc double[K];
        AzModel.Encode(s, x, ms, f);
        Forward(weights, f, h, y, false);
        longChance = y[2];
        return Mean(y, now);
    }
    internal double Grade(CraftSpec s, CraftState x, int target)
    {
        if (x.Quality >= target) return 1;
        if (Simulator.IsFinished(s, x)) return 0;
        Span<double> f = stackalloc double[N], h = stackalloc double[H], y = stackalloc double[K];
        GradeFeatures(s, x, target, f);
        Forward(weights, f, h, y, true);
        return y[0];
    }
}
