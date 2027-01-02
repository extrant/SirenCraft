using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;

namespace SirenCraft.Solver.Legacy90;

// The label of a suffix is the minimum incoming quality needed for gold.
// Normalize quality out of the key. No assumed lucky condition or action.
// The synthesis part is a witnessed Normal route, not a predicted value.
internal sealed class GradeReverse(CraftSpec s, int target)
{
    internal sealed record Line(int Need, CraftAction Move, Line? Tail);
    static readonly CraftAction[] Moves = [ByregotsBlessing,PreciseTouch,DelicateSynthesis,
        GreatStrides,Innovation,TrainedFinesse,PrudentTouch,AdvancedTouch,BasicTouch,PreparatoryTouch,
        StandardTouch,Observe,QuickInnovation,TrainedPerfection,TricksOfTheTrade];
    static readonly CraftAction[] Work = [BasicSynthesis, CarefulSynthesis, Groundwork, PrudentSynthesis, Veneration];
    readonly Dictionary<(CraftState, int), Line?> memo = new();
    int nodes;
    internal Line? Find(CraftState x, int limit = 400)
    {
        if (x.Quality >= target || x.Durability <= 0 || x.Progress >= s.MaxProgress ||
           x.FinalAppraisal > 0 || x.MaterialMiracleMs > 0 || s.MaxProgress - x.Progress > 8 * s.BaseProgress ||
           target - x.Quality > 28 * s.BaseQuality || x.CP > 155) return null;
        memo.Clear(); nodes = limit;
        var line = Visit(x with { Quality = 0 }, 4, x.Quality);
        return line != null && line.Need <= x.Quality ? line : null;
    }

    // A one-turn chance layer for salvage. Count only outcomes with a
    // witnessed follow-up, never condition the real action on a future roll.
    internal double Opportunity(CraftState x, CraftAction a)
    {
        var odds = Simulator.NextConditionOdds(s, x, a);
        double p = Simulator.SuccessRate(x, a), chance = 0;
        for (int b = 0; b < (p < 1 ? 2 : 1); b++)
            for (int i = 0; i < odds.Length; i++)
            {
                if (odds[i] <= 0) continue;
                var y = Simulator.Apply(s, x, a, b == 0, (Condition)i);
                if (y.Quality >= target ? Finish(y, 4) != null : Find(y, 48) != null)
                    chance += odds[i] * (b == 0 ? p : 1 - p);
            }
        return chance;
    }

    Line? Finish(CraftState x, int depth)
    {
        if (x.Progress >= s.MaxProgress) return new(target, None, null);
        if (depth == 0 || x.Durability <= 0) return null;
        x.Condition = Condition.Normal;
        foreach (var a in Work)
        {
            if (a == Veneration && (depth == 1 || x.Veneration > 0) ||
               Simulator.Check(s, x, a) != ActionError.None || Simulator.SuccessRate(x, a) < 1) continue;
            var y = Simulator.Apply(s, x, a, true, Condition.Normal);
            if (y.Progress >= s.MaxProgress) return new(target, a, null);
            if (depth == 1 || a == BasicSynthesis && x.CP >= ActionInfo.Of(CarefulSynthesis).CP) continue;
            if (Finish(y, depth - 1) is { } tail) return new(target, a, tail);
        }
        return null;
    }

    Line? Visit(CraftState x, int depth, int incoming)
    {
        if (incoming >= target) return Finish(x, 4);
        if (depth == 0 || x.Durability <= 0 || x.Progress >= s.MaxProgress || nodes <= 0) return null;
        if (memo.TryGetValue((x, depth), out var known)) return known;
        nodes--;
        Line? best = null;
        foreach (var a in Moves)
        {
            if (nodes <= 0) break;
            if (a == GreatStrides && x.GreatStrides > 0 || a == Innovation && x.Innovation > 0 ||
               a == Observe && depth < 2 || Simulator.Check(s, x, a) != ActionError.None ||
               Simulator.SuccessRate(x, a) < 1) continue;
            var y = Simulator.Apply(s, x, a, true, Condition.Normal);
            int gain = y.Quality;
            // Do not let a favorable progress roll finish before the grade.
            if (a == DelicateSynthesis && incoming + gain < target) continue;
            var tail = Visit(y with { Quality = 0 }, depth - 1, incoming + gain);
            if (tail == null) continue;
            int need = Math.Max(0, tail.Need - gain);
            if (best == null || need < best.Need) best = new(need, a, tail);
            if (need <= incoming) break;
        }
        // Cache witnesses only. Failure can depend on the incoming quality
        // and the remaining node budget.
        if (best != null) memo[(x, depth)] = best;
        return best;
    }
}
