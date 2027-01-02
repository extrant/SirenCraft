using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;

namespace SirenCraft.Solver.Legacy90;

/// <summary>Forward expansion on observed conditions joined to a reverse
/// CP/durability frontier. Every positive-probability branch needs a route.</summary>
internal sealed class SafetyTree(CraftSpec spec, FinishFrontier reverse)
{
    private static readonly CraftAction[] Starts = [IntensiveSynthesis, TricksOfTheTrade,
        Groundwork, CarefulSynthesis, PrudentSynthesis, BasicSynthesis, Veneration,
        MastersMend, ImmaculateMend, Manipulation, TrainedPerfection, SteadyHand,
        RapidSynthesis, HeartAndSoul];
    private readonly FinishPlan proof = new();
    private readonly CraftAction[] scratch = new CraftAction[28];
    public int Joins { get; private set; }
    public int Branches { get; private set; }

    // A single observed step consumes the current condition. The suffix
    // assumes Normal. No new Waste Not is introduced before a Prudent action.
    public bool Join(CraftState x, Span<CraftAction> path, out int n)
    {
        n = 0;
        if (x.Progress >= spec.MaxProgress) return true;
        if (x.Durability <= 0 || path.Length < 2) return false;
        foreach (var a in Starts)
        {
            if (Simulator.Check(spec, x, a) != ActionError.None || Simulator.SuccessRate(x, a) < 1 ||
                a == Veneration && x.Veneration > 0 || a == Manipulation && x.Manipulation > 0 ||
                a == SteadyHand && x.SteadyHand > 0 ||
                a is MastersMend or ImmaculateMend && x.Durability >= spec.MaxDurability) continue;
            var y = Simulator.Apply(spec, x, a, true, Condition.Normal);
            int tail = 0;
            if (y.Progress < spec.MaxProgress && (y.Durability <= 0 ||
                !reverse.Find(y, path[1..], out tail, 4) && !proof.Find(spec, y, path[1..], out tail))) continue;
            path[0] = a;
            n = tail + 1;
            Joins++;
            return true;
        }
        return false;
    }

    // Condition-specific paths are retained until the next observation.
    // A missed proof is not an assertion that completion is impossible.
    public bool Cover(CraftState x, CraftAction a, bool success, Dictionary<Condition, CraftAction[]> paths)
    {
        paths.Clear();
        var odds = Simulator.NextConditionOdds(spec, x, a);
        for (int i = 0; i < odds.Length; i++)
        {
            if (odds[i] <= 0) continue;
            var y = Simulator.Apply(spec, x, a, success, (Condition)i);
            if (!Join(y, scratch, out int n)) { paths.Clear(); return false; }
            paths[(Condition)i] = scratch[..n];
        }
        if (paths.Count == 0) return false;
        Branches += paths.Count;
        return true;
    }

}

/// <summary>Finite differences of the existing value function at a fixed
/// predicted state, in objective value per CP and per durability point.</summary>
internal readonly record struct MarginalPrice(double CP, double Wear)
{
    public static MarginalPrice At(Planner p, CraftSpec goal, CraftState x)
    {
        var neutral = x with { Condition = Condition.Normal };
        double V(CraftState y) => p.Value(goal, y).Value;
        int dc = Math.Min(18, (int)x.CP), dd = Math.Min(10, x.Durability - 1);
        double v = V(neutral);
        double cp = dc <= 0 ? 0 : Math.Max(0, (v - V(neutral with { CP = (short)(x.CP - dc) })) / dc);
        double wear = dd <= 0 ? 0 : Math.Max(0, (v - V(neutral with { Durability = (short)(x.Durability - dd) })) / dd);
        return new(cp, wear);
    }

    public double Delta(CraftSpec s, CraftState x, CraftAction a)
    {
        var y = Simulator.Apply(s, x, a, true, Condition.Normal);
        double units = (y.Progress - x.Progress) * Simulator.SuccessRate(x, a) / s.BaseProgress;
        // One basic synthesis displaces ten durability per 1.2 base units.
        // Credit only part of this since a future buff may be more efficient.
        double dur = y.Durability - x.Durability + 5 * (y.Manipulation - x.Manipulation) +
            10 * ((y.TrainedPerfectionReady || y.TrainedPerfectionActive ? 1 : 0) -
                (x.TrainedPerfectionReady || x.TrainedPerfectionActive ? 1 : 0)) + 4 * units;
        return CP * (y.CP - x.CP) + Wear * dur;
    }
}
