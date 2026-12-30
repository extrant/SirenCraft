using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;
namespace SirenCraft.Solver;

/// <summary>Affordable non-dominated quality plans at this state. CP and durability are
/// simultaneous starting requirements. Quality is a projection, never a safety certificate.</summary>
public sealed class QualityFrontier
{
    public readonly record struct Point(int CP, int Durability, int Gain, CraftAction First);
    private readonly CraftSpec spec;
    private readonly FinishFrontier finish;
    private readonly List<Point> points = new();
    private readonly CraftAction[] actions = new CraftAction[3];
    private readonly CraftState[] states = new CraftState[3];
    private static readonly CraftAction[] Moves = [ByregotsBlessing,PreciseTouch,PreparatoryTouch,AdvancedTouch,
        RefinedTouch,StandardTouch,BasicTouch,PrudentTouch,TrainedFinesse,DelicateSynthesis,Innovation,
        GreatStrides,TrainedPerfection,QuickInnovation,HeartAndSoul,TricksOfTheTrade];

    public QualityFrontier(CraftSpec s) : this(s, new FinishFrontier(s)) { }
    internal QualityFrontier(CraftSpec s, FinishFrontier proof) => (spec, finish) = (s, proof);

    /// <summary>Up to three quality/setup actions followed by up to two Normal progress actions.
    /// Reuses the returned list on the next query. Only for nonterminal states.</summary>
    public IReadOnlyList<Point> Plans(CraftState state, int depth = 3, float seconds = float.PositiveInfinity)
    {
        if (depth is < 1 or > 3 || Simulator.IsFinished(spec, state)) throw new ArgumentOutOfRangeException();
        points.Clear();
        Visit(state, 0, depth, seconds);
        return points;
    }

    private void Visit(CraftState st, int n, int depth, float seconds)
    {
        if (n > 0 && st.Quality > states[0].Quality)
        {
            if (st.Progress >= spec.MaxProgress) Offer(st, n, 0, 1);
            else foreach (var p in finish.Budgets(st, 2))
            {
                if (p.CP > st.CP || p.Durability > st.Durability) continue;
                float cost = 0;
                for (var link = p; link != null; link = link.Tail) cost += ActionInfo.Of(link.First).Seconds;
                if (cost <= seconds) Offer(st, n, p.CP, p.Durability);
            }
        }
        if (n == depth || Simulator.IsFinished(spec, st)) return;
        states[n] = st;
        foreach (var a in Moves)
        {
            ref readonly var info = ref ActionInfo.Of(a);
            if (info.Seconds > seconds ||
               a == Innovation && st.Innovation > 0 || a == GreatStrides && st.GreatStrides > 0 ||
               Simulator.Check(spec, st, a) != ActionError.None) continue;
            // No progress before the final touch. A normal forecast can underestimate
            // good conditions. The actual next turn is always replanned.
            if (a == DelicateSynthesis && (st.FinalAppraisal > 0 ||
                st.Progress + Simulator.ProgressGain(spec, st, a) < spec.MaxProgress)) continue;
            var condition = Condition.Normal;
            var odds = Simulator.NextConditionOdds(spec, st, a);
            for (int i = 0; i < odds.Length; i++) if (odds[i] >= 1) condition = (Condition)i;
            var next = Simulator.Apply(spec, st, a, true, condition);
            if (next.Durability == 0 && next.Progress < spec.MaxProgress) continue;
            actions[n] = a;
            Visit(next, n + 1, depth, seconds - info.Seconds);
        }
    }
    private void Offer(in CraftState end, int n, int cp, int dur)
    {
        for (int k = n - 1; k >= 0; k--)
        {
            var a = actions[k];
            ref var st = ref states[k];
            cp = Simulator.CPCost(st, a) + Math.Max(0, cp - (a == TricksOfTheTrade ? 20 : 0));
            if (a == DelicateSynthesis) dur = 1; // terminal, full potency even on the last durability point
            else
            {
                int heal = st.Manipulation > 0 && !ActionInfo.Of(a).Has(ActionTraits.Free) ? 5 : 0;
                dur = Simulator.DurabilityCost(st, a) + Math.Max(1, dur - heal);
            }
        }
        int gain = end.Quality - states[0].Quality;
        foreach (var p in points) if (p.CP <= cp && p.Durability <= dur && p.Gain >= gain) return;
        for (int i = points.Count - 1; i >= 0; i--)
        {
            var p = points[i];
            if (cp <= p.CP && dur <= p.Durability && gain >= p.Gain) points.RemoveAt(i);
        }
        points.Add(new(cp, dur, gain, actions[0]));
    }
}
