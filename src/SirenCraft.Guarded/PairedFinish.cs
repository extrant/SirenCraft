using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;

namespace SirenCraft.Solver;

public sealed partial class HqSession
{
    private PairedFinish? paired;
    private bool cashOnly;
    public int PairedChecks { get; private set; }
    public int PairedChanges { get; private set; }
    public double LastLower { get; private set; }

    // This policy is an alternative to mid-craft marginal repricing.
    public void EnablePairedFinish(bool immediateOnly = false)
    {
        if (turns != 0 || rescueTree != null) throw new InvalidOperationException();
        cashOnly = immediateOnly;
        if (spec.Expert && frontier != null) paired = new(spec, stepMarginMs);
    }

    private CraftAction CompareFinish(CraftState x, CraftAction incumbent)
    {
        LastLower = 0;
        // The existing conversion DP covers a one-hit finish. Its longer
        // waiting horizon also prices a guaranteed Good following Good Omen.
        if (paired == null || Fork != null || incumbent == None || x.Quality >= spec.MaxQuality ||
            x.Condition == Condition.GoodOmen || spec.MaxProgress - x.Progress <= 1.8 * spec.BaseProgress ||
            x.InnerQuiet < 6 || x.CP > 110 || x.Durability > 40 || x.Manipulation > 2 ||
            x.FinalAppraisal > 0 || x.MaterialMiracleMs > 0 || remaining < 5 ||
            spec.MaxProgress - x.Progress > 6 * spec.BaseProgress || !Allowed(x, incumbent)) return incumbent;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        int ms = (int)Math.Clamp(Math.Floor(remaining * 1000.0), 0, 120000);
        PairedChecks++;
        var next = paired.Decide(x, incumbent, ms, out double bound);
        LastLower = bound;
        // Do not substitute a runner-up for a rejected setup. A short
        // rollout cannot promise the old policy will consume the buff.
        if (next == incumbent || (cashOnly && next != ByregotsBlessing) || !Allowed(x, next)) return incumbent;
        if (tailNet != null && Continue(x, incumbent, next, ms, bound, started) == incumbent) return incumbent;
        PairedChanges++;
        return next;
    }
}

// Price a short, executable conversion into HQ instead of assigning a
// constant exchange rate to CP or durability. Future buffs and condition
// discounts are credited only after observation. No access to game RNG.
internal sealed class PairedFinish(CraftSpec s, int margin, bool fast = false)
{
    private readonly FinishFrontier finish = new(s);
    private static readonly CraftAction[] Alternatives = [ByregotsBlessing,GreatStrides,Innovation,
        QuickInnovation,TrainedFinesse,PrudentTouch,PreciseTouch,BasicTouch,HastyTouch,DaringTouch,Observe];
    private static readonly CraftAction[] Last = [ByregotsBlessing,TrainedFinesse,PrudentTouch,PreciseTouch,
        AdvancedTouch,PreparatoryTouch,BasicTouch,HastyTouch,DaringTouch,DelicateSynthesis];
    private int Cost(CraftAction a) => (int)(ActionInfo.Of(a).Seconds * 1000) + margin;
    private double H(CraftState x) => CraftFactory.HqPercent(x.Quality, s.MaxQuality);
    private bool Legal(CraftState x, CraftAction a) => a != None && !(a == HastyTouch && x.Expedience > 0)
        && Simulator.Check(s, x, a) == ActionError.None;

    // Cheap bounded Normal proof for continuation scoring only. Omitting
    // repairs, free actions and newly cast Waste Not can miss safe lines.
    private static readonly CraftAction[] Work = [Groundwork, CarefulSynthesis, BasicSynthesis, PrudentSynthesis, Veneration];
    private bool Simple(in CraftState x, int depth)
    {
        int need = s.MaxProgress - x.Progress;
        if (need <= 0) return true;
        if (depth == 0 || x.Durability <= 0) return false;
        if (Simulator.ProgressGain(s, x, BasicSynthesis) >= need) return true;
        foreach (var a in Work)
        {
            if (a == Veneration && (x.Veneration > 0 || depth == 1) || !Legal(x, a)) continue;
            var y = Simulator.Apply(s, x, a, true, Condition.Normal);
            if (Simple(y, depth - 1)) return true;
        }
        return false;
    }

    // Each budget names a single suffix. Charge it at the slower action
    // duration even for buffs. Missing a bounded proof must never grant credit.
    internal bool CanFinish(CraftState x, int ms)
    {
        if (ms < 0) return false;
        if (x.Progress >= s.MaxProgress) return true;
        if (x.Durability <= 0 || ms < Cost(BasicSynthesis) || x.FinalAppraisal > 0) return false;
        int need = s.MaxProgress - x.Progress;
        var neutral = x with { Condition = Condition.Normal };
        if (Simulator.ProgressGain(s, neutral, BasicSynthesis) >= need) return true;
        if (need <= s.BaseProgress * 2 && Legal(neutral, CarefulSynthesis) &&
            Simulator.ProgressGain(s, neutral, CarefulSynthesis) >= need) return true;
        int horizon = Math.Min(4, ms / Cost(BasicSynthesis));
        if (fast) return Simple(neutral, horizon);
        foreach (var point in finish.Budgets(neutral, horizon))
            if (point.CP <= x.CP && point.Durability <= x.Durability) return true;
        return false;
    }

    internal double Cash(CraftState x, int ms)
    {
        if (x.Progress >= s.MaxProgress || x.Durability <= 0 || !Legal(x, ByregotsBlessing)) return -1;
        var y = Simulator.Apply(s, x, ByregotsBlessing, true, Condition.Normal);
        return CanFinish(y, ms - Cost(ByregotsBlessing)) ? H(y) : -1;
    }

    private double Tail(CraftState x, int ms)
    {
        double best = H(x);
        if (x.Progress >= s.MaxProgress || best >= 100 || ms < Cost(BasicSynthesis)) return best;
        foreach (var a in Last)
        {
            if (!Legal(x, a)) continue;
            double p = Simulator.SuccessRate(x, a);
            var y = Simulator.Apply(s, x, a, true, Condition.Normal);
            double v = p * H(y) + (1 - p) * H(x);
            if (v <= best || !CanFinish(y, ms - Cost(a))) continue;
            if (p < 1 && !CanFinish(Simulator.Apply(s, x, a, false, Condition.Normal), ms - Cost(a))) continue;
            best = v;
        }
        return best;
    }

    // Enumerate both action outcomes and all observable next conditions.
    // A setup may defer Blessing only with an unconditional cash-out.
    private double Evaluate(CraftState x, CraftAction a, int ms, bool defer, Span<double> values)
    {
        if (!Legal(x, a)) return -1;
        ms -= Cost(a);
        double p = Simulator.SuccessRate(x, a), mean = 0;
        var odds = Simulator.NextConditionOdds(s, x, a);
        for (int fail = 0; fail < (p < 1 ? 2 : 1); fail++)
        {
            var y = Simulator.Apply(s, x, a, fail == 0, Condition.Normal);
            if (!CanFinish(y, ms) || (defer && Cash(y, ms) < 0)) return -1;
            for (int i = 0; i < odds.Length; i++)
            {
                if (odds[i] <= 0) continue;
                var observed = Simulator.Apply(s, x, a, fail == 0, (Condition)i);
                double v = Tail(observed, ms);
                values[i + fail * odds.Length] = v;
                mean += (fail == 0 ? p : 1 - p) * odds[i] * v;
            }
        }
        return mean;
    }

    // Independent common-random-number check of the chosen short-horizon
    // contrast. The interval concerns this rollout model, not full-craft HQ.
    internal static double Lower(ReadOnlySpan<double> differences)
    {
        if (differences.Length < 2) return double.NegativeInfinity;
        int n = 0;
        double mean = 0, m2 = 0;
        foreach (double z in differences)
        {
            double d = z - mean;
            mean += d / ++n;
            m2 += d * (z - mean);
        }
        return mean - 2.4 * Math.Sqrt(Math.Max(0, m2) / (n * (n - 1.0)));
    }
    private double Draw(CraftState x, CraftAction a, ReadOnlySpan<double> table, double roll, double orb)
    {
        var odds = Simulator.NextConditionOdds(s, x, a);
        int j = 0;
        for (int i = 0; i < odds.Length; i++)
        {
            if (odds[i] <= 0) continue;
            j = i;
            if ((orb -= odds[i]) < 0) break;
        }
        return table[j + (roll < Simulator.SuccessRate(x, a) ? 0 : odds.Length)];
    }

    internal CraftAction Decide(CraftState x, CraftAction incumbent, int ms, out double lower)
    {
        lower = 0;
        double cash = Cash(x, ms);
        if (cash < 0 || cash <= H(x)) return incumbent;
        if (incumbent != ByregotsBlessing)
        {
            var y = Simulator.Apply(s, x, incumbent, true, Condition.Normal);
            // Leave the old strategy alone while it preserves the finisher.
            if (Cash(y, ms - Cost(incumbent)) >= 0) return incumbent;
        }
        int size = 2 * Simulator.NextConditionOdds(s, x, incumbent).Length;
        Span<double> before = stackalloc double[size], after = stackalloc double[size], test = stackalloc double[size];
        double prior = Evaluate(x, incumbent, ms, false, before);
        if (prior < 0 || prior >= 100) return incumbent;
        var choice = incumbent;
        double best = prior + 1;
        foreach (var a in Alternatives)
        {
            if (a == incumbent || a == GreatStrides && x.GreatStrides > 0 ||
                a is Innovation or QuickInnovation && x.Innovation > 0 ||
                a == Observe && x.Condition != Condition.GoodOmen) continue;
            double v = Evaluate(x, a, ms, a != ByregotsBlessing, test);
            if (v <= best) continue;
            test.CopyTo(after);
            best = v; choice = a;
        }
        if (choice == incumbent) return incumbent;
        var rng = new Rng(0x541BD92UL + (ulong)x.Step);
        Span<double> diffs = stackalloc double[64];
        for (int i = 0; i < diffs.Length; i++)
        {
            double roll = rng.NextDouble(), orb = rng.NextDouble();
            diffs[i] = Draw(x, choice, after, roll, orb) - Draw(x, incumbent, before, roll, orb);
        }
        lower = Lower(diffs);
        return lower > 1 ? choice : incumbent;
    }
}
