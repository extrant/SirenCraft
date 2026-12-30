using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;
namespace SirenCraft.Solver;

// Guaranteed synthesis on the Normal / Centered, all-misses path. Manipulation
// ticks *after* a nonfatal action; restoring durability from zero is not legal.
// Search only on failed preflights. Only a rescued craft retains this table.
internal sealed partial class CompletionTable
{
    private readonly CraftSpec spec, uncapped;
    private readonly int dmax, scale, windows;
    private readonly int[] memo;
    internal static bool Supports(CraftSpec s) => s.Level == 100 && !s.Expert && s.MaxCP is > 0 and <= 700 &&
        s.MaxDurability is > 0 and <= 80 && s.MaxDurability % 5 == 0 && s.BaseProgress is > 0 and < 1000 &&
        s.SteadyHandCharges == 0 && s.MinimumQuality == 0 &&
        s.ConditionOdds.Skip((int)Condition.Poor + 1).All(p => p == 0);

    internal CompletionTable(CraftSpec s, bool plain = false)
    {
        if (!Supports(s)) throw new ArgumentException(nameof(s));
        windows = plain ? 1 : 9;
        spec = s; uncapped = s.With(maxProgress: 1000000); scale = s.BaseProgress; dmax = s.MaxDurability / 5;
        memo = new int[checked((s.MaxCP + 1) * dmax * 5 * windows * 9 * 3)];
    }
    private int Index(int cp, int d, int v, int w, int m, int tp) =>
        (((((cp * dmax + d - 1) * 5 + v) * windows + w) * 9 + m) * 3 + tp);
    private int Next(int d, int wear, int tick) => d <= wear ? 0 : Math.Min(dmax, d - wear + tick);
    private static void Offer(ref int slot, int value, CraftAction a)
    {
        if (value > (slot >> 8)) slot = (value << 8) | (byte)a;
    }
    private int Max(int cp, int d, int v, int w, int m, int tp)
    {
        if (d <= 0) return 0;
        ref int cached = ref memo[Index(cp, d, v, w, m, tp)];
        if (cached != 0) return cached >> 8;
        int nv = Math.Max(0, v - 1), nw = Math.Max(0, w - 1), nm = Math.Max(0, m - 1), tick = m > 0 ? 1 : 0;
        int wear = tp == 2 ? 0 : w > 0 ? 1 : 2;
        int heal = Math.Min(dmax, d + tick), nt = tp == 2 ? 0 : tp;
        int power = scale * (v > 0 ? 3 : 2);
        int best = 0;
        int normal = Next(d, wear, tick);
        Offer(ref best, power * 6 / 10 + Max(cp, normal, nv, nw, nm, nt), BasicSynthesis);
        if (cp >= 7)
        {
            Offer(ref best, power * 9 / 10 + Max(cp - 7, normal, nv, nw, nm, nt), CarefulSynthesis);
            Offer(ref best, Max(cp - 7, heal, nv, nw, nm, tp), Observe);
        }
        if (cp >= 18)
        {
            Offer(ref best, power * (d >= 2 * wear ? 18 : 9) / 10 +
                Max(cp - 18, Next(d, 2 * wear, tick), nv, nw, nm, nt), Groundwork);
            if (w == 0 && tp != 2) Offer(ref best, power * 9 / 10 +
                Max(cp - 18, Next(d, 1, tick), nv, 0, nm, nt), PrudentSynthesis);
            Offer(ref best, Max(cp - 18, heal, 4, nw, nm, tp), Veneration);
        }
        if (tp == 1) Offer(ref best, Max(cp, heal, nv, nw, nm, 2), TrainedPerfection);
        if (windows > 1 && cp >= 56) Offer(ref best, Max(cp - 56, heal, nv, 4, nm, tp), WasteNot);
        if (windows > 1 && cp >= 98) Offer(ref best, Max(cp - 98, heal, nv, 8, nm, tp), WasteNot2);
        if (cp >= 88) Offer(ref best, Max(cp - 88, Math.Min(dmax, heal + 6), nv, nw, nm, tp), MastersMend);
        if (cp >= 112) Offer(ref best, Max(cp - 112, dmax, nv, nw, nm, tp), ImmaculateMend);
        if (cp >= 96 && spec.ManipulationUnlocked)
            Offer(ref best, Max(cp - 96, d, nv, nw, 8, tp), Manipulation);
        cached = best;
        return best >> 8;
    }
    private static int Tp(CraftState x) => x.TrainedPerfectionReady ? 1 : x.TrainedPerfectionActive ? 2 : 0;
    private static readonly CraftAction[] First = [MuscleMemory,BasicSynthesis,CarefulSynthesis,Groundwork,
        PrudentSynthesis,TrainedPerfection,Veneration,Manipulation,WasteNot,WasteNot2,Observe,MastersMend,ImmaculateMend];

    // The extra progress from Muscle Memory can last until the fifth follow-up.
    private int Open(CraftState x, out CraftAction move)
    {
        move = None;
        if (x.Durability <= 0) return x.Progress;
        if (x.Step > 1 && x.MuscleMemory == 0)
        {
            int value = Max(x.CP, x.Durability / 5, x.Veneration, x.WasteNot, x.Manipulation, Tp(x));
            move = (CraftAction)(memo[Index(x.CP, x.Durability / 5, x.Veneration, x.WasteNot, x.Manipulation, Tp(x))] & 255);
            return x.Progress + value;
        }
        int best = x.Progress;
        foreach (var a in First)
        {
            if (windows == 1 && a is WasteNot or WasteNot2 || Simulator.Check(uncapped, x, a) != ActionError.None) continue;
            var y = Simulator.Apply(uncapped, x, a, true, Condition.Normal);
            int gain = Open(y, out _);
            if (gain > best) { best = gain; move = a; }
        }
        return best;
    }
    public int Maximum(int cp)
    {
        if (cp < 0 || cp > spec.MaxCP) throw new ArgumentOutOfRangeException(nameof(cp));
        return Open(Simulator.Initial(spec) with { CP = (short)cp }, out _);
    }
    public CraftAction[]? Path(int cp, int target)
    {
        if (Maximum(cp) < target) return null;
        var x = Simulator.Initial(spec) with { CP = (short)cp };
        var plan = new List<CraftAction>();
        while (x.Progress < target && plan.Count < 48)
        {
            Open(x, out var a);
            if (a == None || Simulator.Check(uncapped, x, a) != ActionError.None || Simulator.SuccessRate(x, a) < 1) return null;
            x = Simulator.Apply(uncapped, x, a, true, Condition.Normal);
            plan.Add(a);
        }
        return x.Progress >= target ? plan.ToArray() : null;
    }
}
