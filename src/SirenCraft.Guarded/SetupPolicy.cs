using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;

namespace SirenCraft.Solver;

/// <summary>Finite horizon afterstate values for the last Byregot setup.
/// Training masks actions that eat the CP reserved for Byregot and a guaranteed synthesis.
/// A separate HqSession check is always required before using the suggested action.</summary>
public sealed class SetupPolicy
{
    public const int Horizon = 5;
    private const int MaxSpare = 96, Slots = MaxSpare / 2 + 1;
    private static readonly float[] Caps = [1.5f, 2f, 2.5f, 3f, 3.75f, 5f, 7f];
    private static readonly CraftAction[] Setup = [Innovation, GreatStrides, TricksOfTheTrade, Observe];
    private const int Magic = 0x32514353;
    private const int Bins = 8;
    private readonly float[] values = new float[(Horizon + 1) * 2 * Slots * 5 * 4 * Caps.Length * Bins];
    private SetupPolicy() { }

    private static int Index(int depth, bool expert, int spare, int i, int g, int cap)
        => (((((depth * 2 + (expert ? 1 : 0)) * Slots + Math.Clamp(spare / 2, 0, Slots - 1)) * 5 + Math.Min(i, 4)) * 4 + Math.Min(g, 3)) * Caps.Length * Bins + cap);

    private static float Touch(CraftSpec s, CraftState st, int cap)
    {
        float mult = (1f + (st.Innovation > 0 ? .5f : 0) + (st.GreatStrides > 0 ? 1 : 0)) *
            (st.Condition switch { Condition.Good => s.GoodMultiplier, Condition.Excellent => 4f, Condition.Poor => .5f, _ => 1f });
        // Approximate final HQ at bin centres and use a small tie-breaker for quality.
        float q = (cap % Bins + .5f) / Bins;
        float progress = Math.Min(1, mult / Caps[cap / Bins]);
        int predicted = (int)MathF.Round(10000 * (q + (1 - q) * progress));
        return CraftFactory.HqPercent(predicted, 10000) / 100f + .02f * progress;
    }

    private float Choose(CraftSpec s, CraftState st, int depth, int cap, int reserve, out CraftAction choice)
    {
        choice = ByregotsBlessing;
        float best = Touch(s, st, cap);
        if (depth <= 0 || best >= 1.0199f) return best;
        foreach (var a in Setup)
        {
            if (a == Innovation && st.Innovation > 1 || a == GreatStrides && st.GreatStrides > 1 ||
               Simulator.Check(s, st, a) != ActionError.None) continue;
            var next = Simulator.Apply(s, st, a, true, Condition.Normal);
            int spare = next.CP - reserve - 24;
            if (spare < 0) continue;
            int known = Simulator.NextConditionOdds(s, st, a).IndexOf(1d);
            float future = known < 0 ? values[Index(depth - 1, s.Expert, spare, next.Innovation, next.GreatStrides, cap)] :
                Choose(s, next with { Condition = (Condition)known }, depth - 1, cap, reserve, out _);
            float q = future - .0025f;
            if (q > best) { choice = a; best = q; }
        }
        return best;
    }

    // Fitted Q iteration on a tabular afterstate representation. At each depth sample
    // fresh next conditions and back up the best feasible return from the previous layer.
    public static SetupPolicy Fit(CraftSpec ordinary, CraftSpec expert, int draws, ulong seed)
    {
        if (ordinary.Expert || !expert.Expert || draws < 1) throw new ArgumentException();
        var policy = new SetupPolicy();
        var rng = new Rng(seed);
        foreach (var s in new[] { ordinary, expert })
        {
            var st = Simulator.Initial(s) with { Step = 18, Progress = s.MaxProgress - 1, InnerQuiet = 10, Durability = 15 };
            for (int h = 0; h <= Horizon; h++)
                for (int cp = 0; cp <= MaxSpare; cp += 2)
                    for (int i = 0; i <= 4; i++)
                        for (int g = 0; g <= 3; g++)
                        {
                            st.CP = (short)(24 + cp);
                            st.Innovation = (byte)i;
                            st.GreatStrides = (byte)g;
                            var odds = s.ConditionOdds;
                            Span<int> histogram = new int[odds.Length];
                            for (int j = 0; j < draws; j++)
                            {
                                double roll = rng.NextDouble();
                                for (int k = 0; k < odds.Length; k++) if ((roll -= odds[k]) < 0) { histogram[k]++; break; }
                            }
                            for (int cap = 0; cap < Caps.Length * Bins; cap++)
                            {
                                double total = 0;
                                for (int k = 0; k < histogram.Length; k++)
                                {
                                    if (histogram[k] == 0) continue;
                                    st.Condition = (Condition)k;
                                    total += histogram[k] * policy.Choose(s, st, h, cap, 0, out _);
                                }
                                policy.values[Index(h, s.Expert, cp, i, g, cap)] = (float)(total / draws);
                            }
                        }
        }
        return policy;
    }

    public CraftAction Suggest(CraftSpec s, CraftState st, int depth, out float advantage)
    {
        advantage = 0;
        int left = s.MaxProgress - st.Progress;
        if (depth is < 1 or > Horizon || left <= 0 || s.Level != 100 || s.MinimumQuality != 0 ||
            st.InnerQuiet < 6 || st.FinalAppraisal > 0 || st.Durability <= 10 || st.Durability > 35 ||
            st.MaterialMiracleMs > 0 || st.QuickInnovationLeft > 0 || st.Quality >= s.MaxQuality) return None;
        var normal = st with { Condition = Condition.Normal, MuscleMemory = 0, Veneration = 0, GreatStrides = 0, Innovation = 0 };
        if (Simulator.ProgressGain(s, normal, CarefulSynthesis) < left) return None;
        int reserve = Simulator.ProgressGain(s, normal, BasicSynthesis) >= left ? 0 : 7;
        if (st.CP < 24 + reserve || st.CP > 24 + reserve + MaxSpare) return None;
        float ratio = (s.MaxQuality - st.Quality) / (float)Math.Max(1, Simulator.QualityGain(s, normal, ByregotsBlessing));
        if (ratio <= 1) return None;
        int cap = 0;
        while (cap + 1 < Caps.Length && ratio > (Caps[cap] + Caps[cap + 1]) * .5f) cap++;
        cap = cap * Bins + (int)((long)st.Quality * Bins / s.MaxQuality);
        float score = Choose(s, st, depth, cap, reserve, out var choice);
        advantage = score - Touch(s, st, cap);
        return choice;
    }

    public void Save(string path)
    {
        using var w = new BinaryWriter(File.Create(path));
        w.Write(Magic);
        foreach (float x in values) w.Write(x);
    }
    public static SetupPolicy Load(string path)
    {
        var p = new SetupPolicy();
        using var r = new BinaryReader(File.OpenRead(path));
        if (r.ReadInt32() != Magic || r.BaseStream.Length != 4 + 4 * p.values.Length) throw new InvalidDataException();
        for (int i = 0; i < p.values.Length; i++)
        {
            float x = r.ReadSingle();
            if (!float.IsFinite(x) || x < 0 || x > 4) throw new InvalidDataException();
            p.values[i] = x;
        }
        return p;
    }
}
