using SirenCraft.Core;
using System.Text.Json;
using static SirenCraft.Core.CraftAction;
namespace SirenCraft.Solver;

// Positive means cash now. The alternative is part of the input so an
// Observe is not assigned the same opportunity cost as a repair or touch.
public sealed class AdvantageNet
{
    internal const int N = 56, H = 28, Offset = N * H, Size = Offset + H + 1;
    readonly double[] weights;
    internal AdvantageNet(double[] w)
    {
        if (w.Length != Size || w.Any(v => !double.IsFinite(v) || Math.Abs(v) > 100))
            throw new InvalidDataException("Invalid advantage model");
        weights = (double[])w.Clone();
    }
    public static AdvantageNet Load(string path) => new(JsonSerializer.Deserialize<double[]>(File.ReadAllText(path)) ?? []);
    internal static void Encode(CraftSpec s, CraftState x, int ms, CraftAction wait, Span<double> f)
    {
        AzModel.Encode(s, x, ms, f);
        double HQ(CraftState y) => CraftFactory.HqPercent(y.Quality, s.MaxQuality);
        var y = Simulator.Apply(s, x, wait, true, Condition.Normal);
        var cash = Simulator.Apply(s, x, ByregotsBlessing, true, Condition.Normal);
        f[37] = wait == Observe ? 1 : 0;
        f[38] = wait == TricksOfTheTrade ? 1 : 0;
        f[39] = wait is Innovation or QuickInnovation ? 1 : 0;
        f[40] = wait == GreatStrides ? 1 : 0;
        f[41] = wait is Manipulation or ImmaculateMend or MastersMend ? 1 : 0;
        f[42] = Simulator.SuccessRate(x, wait);
        f[43] = (y.CP - x.CP) / 80d;
        f[44] = (y.Durability - x.Durability) / 40d;
        f[45] = (y.Progress - x.Progress) / (double)s.BaseProgress / 5;
        f[46] = (HQ(cash) - HQ(x)) / 50;
        f[47] = (HQ(y) - HQ(x)) / 20;
        f[48] = Simulator.Check(s, y, ByregotsBlessing) == ActionError.None ? 1 : 0;
        f[49] = f[48] == 0 ? 0 : (HQ(Simulator.Apply(s, y, ByregotsBlessing, true, Condition.Normal)) - HQ(cash)) / 40;
        f[50] = y.Durability > 10 ? 1 : 0;
        f[51] = y.CP >= 56 ? 1 : 0;
        f[52] = y.Innovation / 4d;
        f[53] = y.GreatStrides / 3d;
        f[54] = cash.Durability / 30d;
        f[55] = x.Condition == Condition.Good && x.Innovation + x.GreatStrides > 0 ? 1 : 0;
    }
    internal static double Forward(double[] w, ReadOnlySpan<double> f, Span<double> h)
    {
        double y = w[^1];
        for (int j = 0; j < H; j++)
        {
            double v = 0;
            for (int k = 0; k < N; k++) v += w[j * N + k] * f[k];
            h[j] = Math.Tanh(v);
            y += h[j] * w[Offset + j];
        }
        return y;
    }
    internal double Predict(CraftSpec s, CraftState x, int ms, CraftAction wait)
    {
        Span<double> f = stackalloc double[N], h = stackalloc double[H];
        Encode(s, x, ms, wait, f);
        return 20 * Forward(weights, f, h);
    }
}
