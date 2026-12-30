using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;
namespace SirenCraft.Solver;

// Exact resource table for a restricted normal-condition synthesis language.
// Indexed in 5 durability units. Quality, recipe ID, and random outcomes never enter
// the table. The independent simulator always has the last word on a witness.
internal sealed class ReserveTable
{
    [ThreadStatic] private static ReserveTable? recent;
    private readonly int scale, max, limit;
    private readonly int[] memo;
    private ReserveTable(CraftSpec s)
    {
        scale = s.BaseProgress; max = s.MaxDurability / 5; limit = s.MaxCP;
        memo = new int[(limit + 1) * max * 5 * 9 * 3];
    }
    public static ReserveTable? Get(CraftSpec s)
    {
        if (s.Level != 100 || s.Expert || s.MaxDurability % 5 != 0 || s.MaxDurability is < 10 or > 100 ||
            s.MaxCP is < 1 or > 750 || s.BaseProgress is < 1 or > 1000 ||
            s.ConditionOdds[(int)Condition.Primed] != 0) return null;
        if (recent == null || recent.scale != s.BaseProgress || recent.max != s.MaxDurability / 5 ||
            recent.limit < s.MaxCP) recent = new(s);
        return recent;
    }

    private int Index(int cp, int d, int v, int w, int tp) => ((((cp * max + d - 1) * 5 + v) * 9 + w) * 3 + tp);
    // Store progress and first action in the same slot. All arcs either spend CP,
    // lower durability, or advance the once-only Trained Perfection state.
    private int Best(int cp, int d, int v, int w, int tp)
    {
        if (d <= 0) return 0;
        ref int slot = ref memo[Index(cp, d, v, w, tp)];
        if (slot != 0) return slot >> 8;
        int nextV = Math.Max(0, v - 1), nextW = Math.Max(0, w - 1);
        int wear = tp == 2 ? 0 : w > 0 ? 1 : 2;
        int after = tp == 2 ? 0 : tp;
        int unit = scale * (v > 0 ? 3 : 2);
        int best = unit * 6 / 10 + Best(cp, d - wear, nextV, nextW, after);
        CraftAction pick = BasicSynthesis;
        static void Offer(int value, CraftAction a, ref int best, ref CraftAction pick)
        {
            if (value > best) { best = value; pick = a; }
        }
        if (cp >= 7) Offer(unit * 9 / 10 + Best(cp - 7, d - wear, nextV, nextW, after), CarefulSynthesis, ref best, ref pick);
        if (cp >= 18)
        {
            Offer(unit * (d >= 2 * wear ? 18 : 9) / 10 + Best(cp - 18, d - 2 * wear, nextV, nextW, after), Groundwork, ref best, ref pick);
            if (w == 0 && tp != 2) Offer(unit * 9 / 10 + Best(cp - 18, d - 1, nextV, 0, after), PrudentSynthesis, ref best, ref pick);
            if (v == 0) Offer(Best(cp - 18, d, 4, nextW, tp), Veneration, ref best, ref pick);
        }
        if (tp == 1) Offer(Best(cp, d, nextV, nextW, 2), TrainedPerfection, ref best, ref pick);
        if (w == 0 && cp >= 56) Offer(Best(cp - 56, d, nextV, 4, tp), WasteNot, ref best, ref pick);
        if (w == 0 && cp >= 98) Offer(Best(cp - 98, d, nextV, 8, tp), WasteNot2, ref best, ref pick);
        if (d < max && cp >= 88) Offer(Best(cp - 88, Math.Min(max, d + 6), nextV, nextW, tp), MastersMend, ref best, ref pick);
        if (d < max && cp >= 112) Offer(Best(cp - 112, max, nextV, nextW, tp), ImmaculateMend, ref best, ref pick);
        slot = (best << 8) | (byte)pick;
        return best;
    }
    private static int Tp(CraftState x) => x.TrainedPerfectionReady ? 1 : x.TrainedPerfectionActive ? 2 : 0;
    private bool Usable(CraftState x) => x.CP >= 0 && x.CP <= limit && x.Durability <= 5 * max && x.Durability > 0 && x.Durability % 5 == 0 &&
        x.Veneration <= 4 && x.WasteNot <= 8 && x.MaterialMiracleMs == 0 && x.Manipulation == 0 &&
        x.MuscleMemory == 0 && x.FinalAppraisal == 0;

    public int Capacity(CraftState x) => Usable(x) ? Best(x.CP, x.Durability / 5, x.Veneration, x.WasteNot, Tp(x)) : 0;

    public int MinCP(CraftState x, int need)
    {
        if (need <= 0) return 0;
        int lo = 0, hi = x.CP;
        if (Capacity(x) < need) return -1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (Best(mid, x.Durability / 5, x.Veneration, x.WasteNot, Tp(x)) >= need) hi = mid;
            else lo = mid + 1;
        }
        return lo;
    }
    private static readonly CraftAction[][] Openers = [
        [MuscleMemory,TrainedPerfection,Veneration,Groundwork],
        [MuscleMemory,Veneration,Groundwork],
        [MuscleMemory,WasteNot2,Veneration,Groundwork],
        [MuscleMemory,WasteNot,Veneration,Groundwork],
        [MuscleMemory,Groundwork],[]];

    public bool Route(CraftSpec s, CraftState x, Span<CraftAction> route, out int n)
    {
        n = 0;
        if (!Usable(x)) return false;
        x.Condition = Condition.Normal;
        foreach (var start in Openers)
        {
            if (start.Length > route.Length || x.Step != 1 && start.Length > 0) continue;
            var y = x;
            int j = 0;
            foreach (var a in start)
            {
                if (Simulator.Check(s, y, a) != ActionError.None) break;
                y = Simulator.Apply(s, y, a, true, Condition.Normal);
                route[j++] = a;
                if (y.Progress >= s.MaxProgress) { n = j; return true; }
            }
            if (j != start.Length || Capacity(y) < s.MaxProgress - y.Progress) continue;
            while (j < route.Length && Usable(y))
            {
                var a = (CraftAction)(memo[Index(y.CP, y.Durability / 5, y.Veneration, y.WasteNot, Tp(y))] & 255);
                if (a == None || Simulator.Check(s, y, a) != ActionError.None || Simulator.SuccessRate(y, a) < 1) break;
                y = Simulator.Apply(s, y, a, true, Condition.Normal);
                route[j++] = a;
                if (y.Progress >= s.MaxProgress) { n = j; return true; }
            }
        }
        return false;
    }
}
