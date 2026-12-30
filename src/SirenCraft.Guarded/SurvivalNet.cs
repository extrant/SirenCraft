using SirenCraft.Core;
namespace SirenCraft.Solver;

/// <summary>Probability of retaining a fallback after one more touch under the training distribution.
/// A ranking hint, never permission to discard the actual fallback.</summary>
public sealed class SurvivalNet
{
    public const int Inputs = 16, Hidden = 32, Stride = Inputs + 2, Count = Hidden * Stride + 1;
    private readonly float[] weights;
    public SurvivalNet(float[] w)
    {
        if (w.Length != Count || w.Any(x => !float.IsFinite(x))) throw new InvalidDataException();
        weights = (float[])w.Clone();
    }
    public static SurvivalNet Load(string file)
    {
        using var f = new BinaryReader(File.OpenRead(file));
        if (f.ReadInt32() != 0x534E3031 || f.BaseStream.Length != 4 + 4 * Count) throw new InvalidDataException();
        var p = new float[Count];
        for (int i = 0; i < Count; i++) p[i] = f.ReadSingle();
        return new SurvivalNet(p);
    }
    public void Save(string file)
    {
        using var f = new BinaryWriter(File.Create(file));
        f.Write(0x534E3031);
        foreach (float w in weights) f.Write(w);
    }
    public static void Encode(CraftSpec s, in CraftState st, Span<float> x)
    {
        float gap = (s.MaxProgress - st.Progress) / (float)s.BaseProgress;
        x[0] = Math.Min(gap, 40) / 10; x[1] = Math.Min(st.CP, 300f) / 100; x[2] = st.Durability / 40f;
        x[3] = st.TrainedPerfectionActive ? 1 : 0; x[4] = st.TrainedPerfectionReady ? 1 : 0;
        x[5] = st.WasteNot / 4f; x[6] = st.Manipulation / 5f; x[7] = st.Veneration / 4f;
        x[8] = st.MuscleMemory / 5f; x[9] = st.FinalAppraisal > 0 ? 1 : 0; x[10] = st.SteadyHand / 3f;
        x[11] = Math.Min(2, (int)st.SteadyHandLeft); x[12] = s.MaxDurability / 70f;
        x[13] = Math.Min(1, gap / 3.6f); x[14] = Math.Min(1, st.CP / 18f); x[15] = Math.Min(1, st.Durability / 10f);
    }
    public float Predict(CraftSpec s, in CraftState st)
    {
        if (st.Progress >= s.MaxProgress) return 1;
        if (st.Durability <= 0) return 0;
        Span<float> x = stackalloc float[Inputs], h = stackalloc float[Hidden];
        Encode(s, st, x);
        return Forward(weights, x, h);
    }
    public static float Forward(ReadOnlySpan<float> p, ReadOnlySpan<float> x, Span<float> h)
    {
        float z = p[Count - 1];
        for (int j = 0; j < Hidden; j++)
        {
            int k = j * Stride;
            float v = p[k + Inputs];
            for (int i = 0; i < Inputs; i++) v += x[i] * p[k + i];
            h[j] = MathF.Max(0, v);
            z += h[j] * p[k + Inputs + 1];
        }
        return ValueNet.Sigmoid(z);
    }
}
