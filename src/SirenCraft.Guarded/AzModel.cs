using SirenCraft.Core;
using System.Text.Json;

namespace SirenCraft.Solver;

// Categorical distribution of the remaining gain in HQ percentage points.
// Nonuniform bins give more resolution near zero. Input never includes IDs.
public sealed class AzModel
{
    internal const int N = TailValue.N + 5, H = 40, B = 15, A = (int)CraftAction.SteadyHand + 1,
        Out = A + B, Offset = N * H, Size = Offset + (H + 1) * Out;
    internal static ReadOnlySpan<double> Grid => [0, 1, 2, 4, 6, 9, 12, 16, 21, 27, 34, 43, 55, 72, 100];
    readonly double[] weights;
    internal AzModel(double[] w)
    {
        if (w.Length != Size || w.Any(z => !double.IsFinite(z) || Math.Abs(z) > 100))
            throw new InvalidDataException("Invalid AZ weights");
        weights = (double[])w.Clone();
    }
    public static AzModel Load(string path) => new(JsonSerializer.Deserialize<double[]>(File.ReadAllText(path)) ?? []);
    internal static void Encode(CraftSpec s, CraftState x, int ms, Span<double> f)
    {
        TailValue.Encode(s, x, ms * .001, f);
        f[32] = x.Combo == Combo.Observe ? 1 : 0;
        f[33] = x.Condition == Condition.Centered ? 1 : 0;
        f[34] = x.Condition == Condition.Robust ? 1 : 0;
        f[35] = x.TrainedPerfectionActive ? 1 : 0;
        f[36] = x.GreatStrides == 1 || x.Innovation == 1 ? 1 : 0;
    }
    internal static void Forward(double[] w, ReadOnlySpan<double> f, Span<double> h, Span<double> p)
    {
        for (int j = 0; j < H; j++)
        {
            double v = 0;
            for (int k = 0; k < N; k++) v += w[j * N + k] * f[k];
            h[j] = Math.Tanh(v);
        }
        for (int i = 0; i < Out; i++)
        {
            int b = Offset + i * (H + 1);
            double v = w[b + H];
            for (int j = 0; j < H; j++) v += h[j] * w[b + j];
            p[i] = v;
        }
        Softmax(p[..A]); Softmax(p[A..]);
    }
    static void Softmax(Span<double> v)
    {
        double max = double.NegativeInfinity, sum = 0;
        foreach (double x in v) max = Math.Max(max, x);
        for (int i = 0; i < v.Length; i++) sum += v[i] = Math.Exp(v[i] - max);
        for (int i = 0; i < v.Length; i++) v[i] /= sum;
    }
    internal double Predict(CraftSpec s, CraftState x, int ms, Span<double> p)
    {
        Span<double> f = stackalloc double[N], h = stackalloc double[H];
        Encode(s, x, ms, f);
        Forward(weights, f, h, p);
        double mean = 0;
        for (int i = 0; i < B; i++) mean += p[A + i] * Math.Min(100, 100 * f[2] + Grid[i]);
        return mean;
    }
}
