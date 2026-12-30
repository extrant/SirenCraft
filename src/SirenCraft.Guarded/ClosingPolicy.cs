using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;

namespace SirenCraft.Solver;

public sealed partial class HqSession
{
    private bool closeOut, deadline, guardQuality;
    private bool? lowAtEntry;
    public void EnableDeadline(bool onlyLow = false)
    {
        if (turns != 0) throw new InvalidOperationException("Configure before starting");
        deadline = spec.Expert;
        guardQuality = onlyLow;
    }
    // Before this threshold the actions, planner and certificates are identical
    // to the baseline. The recipe clock already includes a one-second reserve.
    private CraftAction SpendBeforeTimeout(CraftState x, CraftAction proposed)
    {
        if (remaining > 21) return proposed;
        // Decide once, before planning any intervention. No terminal quality or future rolls.
        lowAtEntry ??= 100L * x.Quality <= 55L * spec.MaxQuality;
        if (guardQuality && lowAtEntry != true || x.Quality >= spec.MaxQuality || x.InnerQuiet < 3 || x.CP < 12) return proposed;
        var plan = (middle ??= new(spec)).Project(x, 9, 64, remaining);
        if (plan is not { } q || q.Path[0] == proposed ||
           Hq(x.Quality + q.Gain) <= Hq(x.Quality) + .005 || !Allowed(x, q.Path[0])) return proposed;
        EndChanges++;
        return q.Path[0];
    }
    private Planner? urgent;
    private ClosingPolicy? closing;
    public int ClockTurns { get; private set; }
    public int EndChanges { get; private set; }

    public void EnableClosingPolicy()
    {
        if (turns != 0) throw new InvalidOperationException("Configure before starting");
        if (!spec.Expert) return;
        closeOut = true;
        urgent = new Planner(planner.Net) { TimePrice = .0025f, GuardedEstimates = true };
    }

    // Only pay a larger time price as the available animation time approaches
    // the time needed to convert the remaining resources.
    private Planner TimedSearch(CraftState x)
    {
        if (urgent != null && remaining < 17 + .26 * x.CP + .39 * x.Durability + 1.5 * x.Manipulation)
        {
            ClockTurns++;
            return urgent;
        }
        return SearchPlanner(x);
    }

    private CraftAction CloseOut(CraftState x, CraftAction proposal)
    {
        if (!closeOut || x.FinalAppraisal > 0 || x.Quality >= spec.MaxQuality ||
            spec.MaxProgress - x.Progress > spec.BaseProgress * 18 / 10 ||
            (remaining > 21 && (x.CP > 88 || x.InnerQuiet < 5 || x.Durability > 25 || x.Manipulation > 1))) return proposal;
        closing ??= new(spec);
        var move = closing.Decide(x, proposal, remaining);
        if (move != proposal && move != None && Allowed(x, move))
        {
            EndChanges++;
            return move;
        }
        return proposal;
    }
}

// Restricted stochastic lookahead: retain a certain one-step synthesis after
// each outcome, price only quality available by the end of the search.
internal sealed class ClosingPolicy(CraftSpec s)
{
    private readonly Dictionary<(CraftState, int, int), double> memo = new();
    private static readonly CraftAction[] Pool = [ByregotsBlessing,GreatStrides,Innovation,QuickInnovation,
        TrainedPerfection,PreciseTouch,PrudentTouch,PreparatoryTouch,HastyTouch,DaringTouch,
        BasicTouch,AdvancedTouch,TrainedFinesse,DelicateSynthesis,TricksOfTheTrade,Observe];
    private bool CanEnd(CraftState x)
    {
        if (x.Progress >= s.MaxProgress) return true;
        if (x.Durability < 1 || x.FinalAppraisal != 0) return false;
        int left = s.MaxProgress - x.Progress;
        return left <= s.BaseProgress * 12 / 10 || x.CP >= 7 && left <= s.BaseProgress * 18 / 10;
    }
    private double Score(CraftState x) => CraftFactory.HqPercent(x.Quality, s.MaxQuality) + .05 * x.Quality / s.MaxQuality;
    private double Evaluate(CraftState x, CraftAction a, int depth, int ticks)
    {
        if (a == None || Simulator.Check(s, x, a) != ActionError.None || a == HastyTouch && x.Expedience != 0) return -1;
        int budget = ticks - (ActionInfo.Of(a).Seconds > 2 ? 2 : 1);
        if (budget < 0) return -1;
        double p = Simulator.SuccessRate(x, a), v = 0;
        for (int j = 0; j < (p < 1 ? 2 : 1); j++)
        {
            double weight = j == 0 ? p : 1 - p;
            var y = Simulator.Apply(s, x, a, j == 0, Condition.Normal);
            if (!CanEnd(y)) return -1;
            bool end = y.Progress >= s.MaxProgress;
            if (!end && budget < 2) return -1;
            if (end || depth == 1 || budget == 2 || y.Quality >= s.MaxQuality)
            {
                v += weight * Score(y);
                continue;
            }
            var odds = Simulator.NextConditionOdds(s, x, a);
            for (int i = 0; i < odds.Length; i++)
            {
                if (odds[i] == 0) continue;
                y.Condition = (Condition)i;
                v += weight * odds[i] * Best(y, depth - 1, budget);
            }
        }
        return v;
    }
    private static bool Skip(CraftState x, CraftAction a, int depth) =>
        depth == 1 && !ActionInfo.Of(a).Has(ActionTraits.Quality) ||
        a == Innovation && x.Innovation > 0 || a == GreatStrides && x.GreatStrides > 0 ||
        a == AdvancedTouch && x.Combo is not (Combo.StandardTouch or Combo.Observe);
    private double Best(CraftState x, int depth, int ticks)
    {
        var key = (x, depth, ticks);
        if (memo.TryGetValue(key, out var value)) return value;
        value = Score(x);
        foreach (var a in Pool)
            if (!Skip(x, a, depth)) value = Math.Max(value, Evaluate(x, a, depth, ticks));
        memo[key] = value;
        return value;
    }
    public CraftAction Decide(CraftState x, CraftAction proposal, float remaining)
    {
        if (!CanEnd(x)) return proposal;
        int ticks = (int)Math.Min(10, remaining / 1.25);
        memo.Clear();
        double current = Evaluate(x, proposal, 3, ticks);
        if (current < 0 && remaining > 14) return proposal;
        double limit = Math.Max(Score(x), current) + (remaining < 16 ? .05 : 2);
        var move = proposal;
        foreach (var a in Pool)
        {
            if (a == proposal || Skip(x, a, 3)) continue;
            double v = Evaluate(x, a, 3, ticks);
            if (v > limit) { move = a; limit = v; }
        }
        return move;
    }
}
