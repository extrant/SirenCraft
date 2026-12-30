using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;
namespace SirenCraft.Solver;

public sealed partial class HqSession
{
    private ContingentPlan? contingency;
    public bool Contingent => contingency != null;
    public int MiracleUses => contingency?.Miracles ?? 0;
    public int BranchTests => contingency?.Tests ?? 0;
    public int UnsafeBranches => contingency?.Rejected ?? 0;
    public int DeepTurns => contingency?.DeepTurns ?? 0;
    public void EnableAdaptiveDepth(bool valueReserve = false)
    {
        if (contingency == null) return;
        contingency.Adaptive = true;
        contingency.ValueReserve = valueReserve;
    }
    public int Changes => contingency?.Changes ?? 0;
}

internal sealed partial class CompletionTable
{
    // The proof never activates Material Miracle. All random next conditions in
    // the supported ordinary recipes have identical synthesis costs and potency.
    public int Capacity(CraftState x, out CraftAction a)
    {
        a = None;
        if (x.Progress >= spec.MaxProgress || x.Durability <= 0) return x.Progress;
        if (windows == 1)
        {
            // Never rely on an expiry of Waste Not during Miracle. Round spare
            // durability down and ignore extra Primed ticks for the lower bound.
            if (x.WasteNot != 0 || x.Durability < 5) return -1;
            x.Durability = (short)(x.Durability / 5 * 5);
            x.Veneration = (byte)Math.Min(4, (int)x.Veneration);
            x.Manipulation = (byte)Math.Min(8, (int)x.Manipulation);
            x.MaterialMiracleMs = 0;
        }
        if (x.CP < 0 || x.CP > spec.MaxCP || x.Durability > spec.MaxDurability || x.Durability % 5 != 0 ||
           x.Veneration > 4 || x.WasteNot > 8 || x.Manipulation > 8 || x.MaterialMiracleMs > 0 ||
           x.FinalAppraisal > 0) return -1;
        x.Condition = Condition.Normal;
        return Open(x, out a);
    }

    public CraftAction[]? Opening()
    {
        var baseline = Path(spec.MaxCP, spec.MaxProgress);
        if (baseline != null || !spec.Specialist) return baseline;
        // Certified specialist prefixes spend the actual once-only charge.
        foreach (CraftAction[] prefix in new CraftAction[][]{
            [MuscleMemory,Veneration,HeartAndSoul,TricksOfTheTrade],
            [MuscleMemory,Veneration,HeartAndSoul,IntensiveSynthesis],
            [MuscleMemory,TrainedPerfection,Veneration,Groundwork,HeartAndSoul,TricksOfTheTrade],
            [MuscleMemory,Veneration,Groundwork,HeartAndSoul,IntensiveSynthesis]})
        {
            var x = Simulator.Initial(spec);
            var path = new List<CraftAction>();
            foreach (var a in prefix)
            {
                if (Simulator.Check(spec, x, a) != ActionError.None) break;
                x = Simulator.Apply(spec, x, a, true, Condition.Normal);
                path.Add(a);
            }
            if (path.Count != prefix.Length || Capacity(x, out _) < spec.MaxProgress) continue;
            while (path.Count < 48 && x.Progress < spec.MaxProgress)
            {
                Capacity(x, out var a);
                if (a == None || Simulator.Check(spec, x, a) != ActionError.None) break;
                path.Add(a);
                x = Simulator.Apply(spec, x, a, true, Condition.Normal);
            }
            if (x.Progress >= spec.MaxProgress) return path.ToArray();
        }
        return null;
    }
}

// Receding horizon stochastic DP. Capacity gates every positive-probability
// child BEFORE reward aggregation. A missed branch cannot be traded for HQ.
internal sealed class ContingentPlan(CraftSpec s, CompletionTable stock, CraftAction[] opening, bool flexible, bool useMiracle = false)
{
    private CompletionTable? plain;
    internal CompletionTable Active { get; private set; } = stock;
    public int Miracles { get; private set; }
    public bool Adaptive { get; set; }
    public bool ValueReserve { get; set; }
    public int DeepTurns { get; private set; }
    private int turns;
    private readonly int soulAt = Array.IndexOf(opening, HeartAndSoul);
    internal int CopyOpening(Span<CraftAction> path)
    {
        opening.CopyTo(path);
        return opening.Length;
    }
    public int Tests { get; private set; }
    public int Rejected { get; private set; }
    public int Changes { get; private set; }
    private readonly record struct Choice(CraftAction Move, double Score);
    private readonly Dictionary<(CraftState, int), Choice> cache = new();
    private static readonly CraftAction[] Options = [TricksOfTheTrade,IntensiveSynthesis,PreciseTouch,
        ByregotsBlessing,HastyTouch,PrudentTouch,DelicateSynthesis,PreparatoryTouch,Innovation,
        GreatStrides,BasicTouch,Groundwork,CarefulSynthesis,PrudentSynthesis,BasicSynthesis,
        RapidSynthesis,Veneration,TrainedPerfection,ImmaculateMend];
    private double Reward(CraftState x, int capacity)
    {
        double h = CraftFactory.HqPercent(x.Quality, s.MaxQuality) / 100.0;
        if (x.Progress >= s.MaxProgress || x.Quality >= s.MaxQuality) return h;
        double surplus = Math.Clamp((capacity - s.MaxProgress) / (double)s.BaseProgress, 0, 18);
        double touch = s.BaseQuality * (1 + .1 * x.InnerQuiet) / s.MaxQuality;
        if (ValueReserve && s.MaxQuality > 12 * s.BaseQuality)
        {
            // Work in equivalent future touches. Credit safe progress headroom,
            // quiet stacks and the remaining ability to pay for a finisher.
            double future = surplus * .34 * (1 + .08 * x.InnerQuiet);
            double finish = Math.Min(1, x.CP / 24.0) * (.21 * x.InnerQuiet) * Math.Min(1, surplus * .7);
            double units = future + finish + .24 * x.InnerQuiet;
            int q = Math.Min(s.MaxQuality, x.Quality + (int)(s.BaseQuality * units));
            return .5 * CraftFactory.HqPercent(q, s.MaxQuality) / 100 + .5 * q / s.MaxQuality;
        }
        return h + (1 - h) * Math.Min(.80, .24 * x.Quality / s.MaxQuality +
            .15 * Math.Min(1, touch * x.InnerQuiet) + .20 * Math.Min(1, surplus * touch / 3.0));
    }

    private Choice Solve(CraftState x, int depth)
    {
        if (cache.TryGetValue((x, depth), out var hit)) return hit;
        int capacity = Active.Capacity(x, out var safe);
        if (capacity < s.MaxProgress) return new(None, double.NegativeInfinity);
        if (depth == 0 || Simulator.IsFinished(s, x) || x.Quality == s.MaxQuality) return new(safe, Reward(x, capacity));
        Choice best = new(safe, double.NegativeInfinity);
        for (int i = -1; i < Options.Length; i++)
        {
            var a = i < 0 ? safe : Options[i];
            if (i >= 0 && (a == safe || a == HastyTouch && x.Expedience > 0 || a == Veneration && x.Veneration > 0 ||
                a == ImmaculateMend && x.Durability > 15 || a == Innovation && x.Innovation > 0 ||
                a == GreatStrides && x.GreatStrides > 0) || Simulator.Check(s, x, a) != ActionError.None) continue;
            double p = Simulator.SuccessRate(x, a);
            var odds = Simulator.NextConditionOdds(s, x, a);
            double value = 0;
            bool valid = true;
            for (int f = 0; f < (p < 1 ? 2 : 1) && valid; f++)
            {
                var next = Simulator.Apply(s, x, a, f == 0, Condition.Normal);
                // The leaf uses the condition-independent progress lower bound.
                // Earlier branches retain the condition and its forced successors.
                if (depth == 1 || Simulator.IsFinished(s, next))
                {
                    Tests++;
                    var leaf = Solve(next, 0);
                    if (!double.IsFinite(leaf.Score)) { valid = false; break; }
                    value += (f == 0 ? p : 1 - p) * leaf.Score;
                    continue;
                }
                for (int c = 0; c < odds.Length; c++)
                {
                    if (odds[c] <= 0) continue;
                    Tests++;
                    next.Condition = (Condition)c;
                    var child = Solve(next, depth - 1);
                    if (!double.IsFinite(child.Score)) { valid = false; break; }
                    value += (f == 0 ? p : 1 - p) * odds[c] * child.Score;
                }
            }
            if (!valid) { Rejected++; continue; }
            value -= .0006 * ActionInfo.Of(a).Seconds;
            if (value > best.Score + 1e-9) best = new(a, value);
        }
        cache[(x, depth)] = best;
        return best;
    }
    public CraftAction Next(CraftState x)
    {
        // Follow the verified opening until the Muscle Memory setup and any
        // specialist prefix are complete. Never extend a time-constrained route.
        int at = turns++;
        if (!flexible || x.Step == 1 || x.MuscleMemory > 0 || soulAt >= 0 && at <= soulAt + 1)
        {
            if (at >= opening.Length) return None;
            var y = x;
            for (int i = at; i < opening.Length; i++)
            {
                var a = opening[i];
                if (Simulator.Check(s, y, a) != ActionError.None || Simulator.SuccessRate(y, a) != 1) return None;
                y = Simulator.Apply(s, y, a, true, Condition.Normal);
                if (y.Progress >= s.MaxProgress) return opening[at];
            }
            return None;
        }
        if (useMiracle && x.WasteNot == 0 && x.MaterialMiracleLeft > 0 && x.MaterialMiracleMs == 0 &&
            x.Quality < s.MaxQuality && x.Condition is not (Condition.Good or Condition.Excellent) && turns < 80 &&
            Simulator.Check(s, x, MaterialMiracle) == ActionError.None)
        {
            plain ??= new CompletionTable(s, true);
            // A free reroll is allowed only after a condition-independent
            // certificate that needs neither a new Waste Not nor any procs.
            if (plain.Capacity(x, out _) >= s.MaxProgress)
            {
                Active = plain;
                Miracles++;
                return MaterialMiracle;
            }
        }
        int margin = Active.Capacity(x, out var safe) - s.MaxProgress;
        if (margin < 0) return None;
        if (turns > 80 || x.Quality >= s.MaxQuality) return safe;
        cache.Clear();
        // At a narrow margin there are few admissible actions. Extra depth then
        // resolves setup moves that pay only on the third or fourth turn.
        int depth = 2;
        if (Adaptive && x.MaterialMiracleMs <= 0 && x.WasteNot <= 8 &&
            (margin < 2 * s.BaseProgress || x.CP <= 55 || x.InnerQuiet >= 3 && x.GreatStrides > 0))
        {
            depth = margin < s.BaseProgress && x.CP <= 42 ? 4 : 3;
            DeepTurns++;
        }
        var result = Solve(x, depth);
        if (result.Move != safe) Changes++;
        return result.Move;
    }
}
