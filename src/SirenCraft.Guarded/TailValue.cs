using SirenCraft.Core;
using System.Text.Json;
namespace SirenCraft.Solver;

/// <summary>Predict the remaining gain in HQ points under the logged policy.
/// No action, gear identity, episode seed or future observation is an input.</summary>
public sealed class TailValue
{
    internal const int N = 32, Hidden = 32, Offset = N * Hidden, Size = Offset + Hidden + 1;
    private readonly double[] weights;
    internal TailValue(double[] w)
    {
        if (w.Length != Size || !w.All(double.IsFinite)) throw new InvalidDataException("Bad tail value model");
        weights = (double[])w.Clone();
    }
    public static TailValue Load(string path) => new(JsonSerializer.Deserialize<double[]>(File.ReadAllText(path)) ?? []);
    internal static void Encode(CraftSpec s, CraftState x, double seconds, Span<double> f)
    {
        double need = (s.MaxProgress - x.Progress) / (double)s.BaseProgress;
        double gap = (s.MaxQuality - x.Quality) / (double)s.BaseQuality;
        f[0] = 1;
        f[1] = Math.Min(1.5, gap / 40);
        f[2] = CraftFactory.HqPercent(x.Quality, s.MaxQuality) / 100d;
        f[3] = Math.Min(1.5, need / 6);
        f[4] = x.CP / 120d; f[5] = x.Durability / 40d;
        f[6] = x.InnerQuiet * .1; f[7] = x.Innovation / 4d; f[8] = x.GreatStrides / 3d;
        f[9] = x.Manipulation / 6d; f[10] = x.WasteNot / 4d; f[11] = x.Veneration / 4d;
        f[12] = Math.Min(seconds / 65, 1.5);
        f[13] = x.TrainedPerfectionReady || x.TrainedPerfectionActive ? 1 : 0;
        f[14] = x.Expedience > 0 ? 1 : 0; f[15] = x.QuickInnovationLeft > 0 ? 1 : 0;
        f[16] = x.Condition == Condition.Good ? 1 : 0; f[17] = x.Condition == Condition.GoodOmen ? 1 : 0;
        f[18] = x.Condition == Condition.Pliant ? 1 : 0; f[19] = x.Condition == Condition.Sturdy ? 1 : 0;
        f[20] = x.Condition == Condition.Malleable ? 1 : 0; f[21] = x.Condition == Condition.Primed ? 1 : 0;
        f[22] = x.MaterialMiracleMs / 45000d; f[23] = Math.Min(1, seconds / 15);
        f[24] = x.CP >= 24 ? 1 : 0; f[25] = x.CP >= 56 ? 1 : 0;
        f[26] = x.Durability > 10 ? 1 : 0; f[27] = need <= 1.2 ? 1 : 0;
        f[28] = need <= 1.8 ? 1 : 0;
        f[29] = Math.Min(gap, Simulator.QualityGain(s, x, CraftAction.ByregotsBlessing) / (double)s.BaseQuality) / 20;
        f[30] = x.InnerQuiet == 10 ? 1 : 0; f[31] = s.BaseQuality / (double)s.MaxQuality * 80;
    }
    internal static double Forward(ReadOnlySpan<double> w, ReadOnlySpan<double> f, Span<double> h)
    {
        double v = w[Size - 1];
        for (int j = 0; j < Hidden; j++)
        {
            double z = 0;
            for (int i = 0; i < N; i++) z += w[j * N + i] * f[i];
            h[j] = Math.Tanh(z); v += w[Offset + j] * h[j];
        }
        return v;
    }
    internal double Predict(CraftSpec s, CraftState x, double seconds)
    {
        double hq = CraftFactory.HqPercent(x.Quality, s.MaxQuality);
        if (x.Progress >= s.MaxProgress || seconds <= 0 || x.Durability <= 0 || hq == 100) return hq;
        Span<double> f = stackalloc double[N], h = stackalloc double[Hidden];
        Encode(s, x, seconds, f);
        return Math.Clamp(hq + 60 * Forward(weights, f, h), hq, 100);
    }
}
