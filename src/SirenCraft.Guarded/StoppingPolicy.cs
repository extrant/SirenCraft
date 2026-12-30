using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;
namespace SirenCraft.Solver;

public sealed partial class HqSession
{
    private StoppingPolicy? stopping;
    private int stepMarginMs;
    private double clockStart, elapsed;
    private long reservedMs;
    public int TimingChanges { get; private set; }
    public int TimingSearches { get; private set; }

    /// <summary>Opt-in single expert craft. Call before starting. False means refuse.
    /// The time bound assumes each step fits its animation plus the supplied margin.</summary>
    public bool ConfigureStopping(int marginMs, GainDistribution? gain = null, double risk = .12, bool optimize = true, bool limitForecast = true)
    {
        if (turns != 0 || stopping != null || stepMarginMs != 0) throw new InvalidOperationException();
        if (marginMs < 0 || marginMs > 5000) throw new ArgumentOutOfRangeException(nameof(marginMs));
        if (!double.IsFinite(risk) || risk < 0 || risk > 1) throw new ArgumentOutOfRangeException(nameof(risk));
        if (!spec.Expert) return true;
        clockStart = remaining;
        stepMarginMs = marginMs;
        if (optimize)
        {
            stopping = new(spec, gain, risk, marginMs, limitForecast);
            urgent = new Planner(planner.Net) { TimePrice = .0025f, GuardedEstimates = true };
        }
        Span<CraftAction> route = stackalloc CraftAction[48];
        return TryFinish(Simulator.Initial(spec), route, out _);
    }

    /// <summary>Optional actual elapsed wall time at the start of each turn, including animation,
    /// server, planner and scheduling delays. Without observations the full margin is charged.</summary>
    public void ObserveElapsed(double seconds)
    {
        if (clockStart <= 0 || !double.IsFinite(seconds) || seconds < elapsed)
            throw new ArgumentOutOfRangeException(nameof(seconds));
        elapsed = seconds;
        reservedMs = 0;
        remaining = (float)(clockStart - seconds);
    }
    private void Charge(CraftAction a)
    {
        remaining -= ActionInfo.Of(a).Seconds + stepMarginMs * .001f;
        if (stepMarginMs != 0) reservedMs += (int)(ActionInfo.Of(a).Seconds * 1000) + stepMarginMs;
    }

    // 2.6f can be less than a 2500 + 100 ms certificate. On a rejected
    // retained path, compare against the actual clock in integer milliseconds.
    // Never enlarge the budget for speculative actions or waive the 1s reserve.
    private bool VerifiedTimeFits(ReadOnlySpan<CraftAction> path)
    {
        if (stepMarginMs == 0 || !double.IsFinite(clockStart)) return false;
        long cost = reservedMs;
        foreach (var a in path) cost += (int)(ActionInfo.Of(a).Seconds * 1000) + stepMarginMs;
        // Compensate for double roundoff at exact millisecond boundaries.
        return cost + Math.Ceiling(elapsed * 1000 - 1e-7) <= clockStart * 1000;
    }

    // Timed HQ sessions reserve one second in the constructor. Release at most
    // half of it only for immediate completion after a fresh clock observation.
    // This never buys an extra quality decision or a multi-step continuation.
    internal bool CanCommitLast(CraftState state, ReadOnlySpan<CraftAction> path)
    {
        if (path.Length != 1 || !spend || !double.IsFinite(clockStart) || elapsed <= 0 ||
           reservedMs != 0 || stepMarginMs <= 0 || state.Durability <= 0) return false;
        var a = path[0];
        if (a == None || Simulator.Check(spec, state, a) != ActionError.None ||
           Simulator.SuccessRate(state, a) != 1 || !ActionInfo.Of(a).Has(ActionTraits.Progress) ||
           Simulator.Apply(spec, state, a, true, Condition.Normal).Progress < spec.MaxProgress) return false;
        double used = Math.Ceiling(elapsed * 1000 - 1e-7) + Math.Ceiling(ActionInfo.Of(a).Seconds * 1000) + stepMarginMs;
        return used <= clockStart * 1000 + 500;
    }

    private CraftAction StopOrContinue(CraftState x, CraftAction proposed)
    {
        if (stopping == null || !stopping.NearEnd(x, remaining)) return proposed;
        TimingSearches++;
        var action = stopping.Decide(x, proposed, remaining);
        if (action == proposed || action == None || !Allowed(x, action)) return proposed;
        TimingChanges++;
        return action;
    }
}

/// <summary>Finite horizon stopping over safe quality actions. Every successor retains
/// a deterministic finishing synthesis. Risk is a nested mixture of expectation
/// and the conditional mean of the worst 20% of successor values.</summary>
internal sealed class StoppingPolicy(CraftSpec s, GainDistribution? net, double risk, int margin, bool limitForecast)
{
    private static readonly CraftAction[] Moves = [ByregotsBlessing,Innovation,GreatStrides,QuickInnovation,
        HastyTouch,DaringTouch,TricksOfTheTrade,PreciseTouch,PrudentTouch,TrainedFinesse,
        BasicTouch,PreparatoryTouch,AdvancedTouch,Observe,TrainedPerfection,DelicateSynthesis];
    private readonly Dictionary<(CraftState, int), double> cache = new();
    private readonly Dictionary<(CraftState, int), double> predictions = new();
    private int Cost(CraftAction a) => (int)(ActionInfo.Of(a).Seconds * 1000) + margin;
    private bool End(CraftState x, int ms)
    {
        if (x.Progress >= s.MaxProgress) return true;
        if (x.Durability <= 0 || x.FinalAppraisal > 0 || ms < Cost(BasicSynthesis)) return false;
        int left = s.MaxProgress - x.Progress;
        return left <= s.BaseProgress * 12 / 10 || x.CP >= 7 && left <= s.BaseProgress * 18 / 10;
    }
    public bool NearEnd(CraftState x, float seconds) =>
        x.Quality < s.MaxQuality && x.InnerQuiet >= 5 && x.FinalAppraisal == 0 &&
        (x.CP <= 82 && x.Durability <= 30 && x.Manipulation <= 2 || seconds <= 22) &&
        End(x, Millis(seconds)) && seconds >= 5;
    private static int Millis(float seconds) => (int)Math.Clamp(Math.Floor(1000.0 * seconds), 0, 120000);
    private double H(CraftState x) => CraftFactory.HqPercent(x.Quality, s.MaxQuality) + .08 * x.Quality / s.MaxQuality;
    private bool Possible(CraftState x, CraftAction a) => a != None &&
        !(a == HastyTouch && x.Expedience > 0) && Simulator.Check(s, x, a) == ActionError.None;
    private static bool Skip(CraftState x, CraftAction a) =>
        a == Innovation && x.Innovation > 1 || a == GreatStrides && x.GreatStrides > 0 ||
        a == AdvancedTouch && x.Combo is not (Combo.StandardTouch or Combo.Observe) ||
        a == Observe && x.GreatStrides == 0 && x.Condition != Condition.GoodOmen;
    private double Score(CraftState x, CraftAction a, int ms, int depth)
    {
        ms -= Cost(a);
        if (ms < 0 || !Possible(x, a)) return -1;
        double p = Simulator.SuccessRate(x, a);
        var odds = Simulator.NextConditionOdds(s, x, a);
        Span<double> val = stackalloc double[odds.Length * 2], prob = stackalloc double[odds.Length * 2];
        int n = 0;
        double mean = 0;
        for (int b = 0; b < (p < 1 ? 2 : 1); b++)
        {
            var y = Simulator.Apply(s, x, a, b == 0, Condition.Normal);
            if (!End(y, ms)) return -1;
            double weight = b == 0 ? p : 1 - p;
            bool stop = y.Progress >= s.MaxProgress || y.Quality >= s.MaxQuality || ms < Cost(BasicSynthesis) + 1250 + margin;
            if (stop || depth == 0 || a == ByregotsBlessing)
            {
                double v = H(y);
                // A long-horizon forecast can displace the finisher in short clocks.
                // Require room for another full lookahead and synthesis, or use
                // only the explicit conversion values at this horizon.
                if (!stop && net != null && (!limitForecast || ms >= 4 * Cost(BasicSynthesis)) &&
                   a != ByregotsBlessing && y.Durability > 10 && y.CP <= 115 &&
                   y.Durability <= 45 && ms >= 2 * Cost(BasicSynthesis))
                {
                    y.Condition = Condition.Normal;
                    if (!predictions.TryGetValue((y, ms), out var forecast))
                        predictions[(y, ms)] = forecast = net.Estimate(s, y, ms * .001, risk);
                    // Discount learned continuation. The guaranteed stop is always available.
                    v += .65 * Math.Max(0, forecast - v);
                }
                val[n] = v; prob[n++] = weight; mean += weight * v;
                continue;
            }
            for (int i = 0; i < odds.Length; i++)
            {
                if (odds[i] <= 0) continue;
                y.Condition = (Condition)i;
                double v = Best(y, ms, depth - 1);
                val[n] = v; prob[n++] = weight * odds[i]; mean += weight * odds[i] * v;
            }
        }
        if (risk == 0 || n <= 1) return mean;
        val[..n].Sort(prob[..n]);
        double tail = 0, left = .2;
        for (int i = 0; i < n && left > 0; i++)
        {
            double w = Math.Min(left, prob[i]); left -= w; tail += 5 * w * val[i];
        }
        return mean + risk * (tail - mean);
    }
    private double Best(CraftState x, int ms, int depth)
    {
        // Depth is part of the key even for free actions.
        var key = (x, ms * 4 + depth);
        if (cache.TryGetValue(key, out double v)) return v;
        v = H(x);
        foreach (var a in Moves)
        {
            if (Skip(x, a) || depth == 0 && !ActionInfo.Of(a).Has(ActionTraits.Quality)) continue;
            v = Math.Max(v, Score(x, a, ms, depth));
        }
        cache[key] = v;
        return v;
    }
    public CraftAction Decide(CraftState x, CraftAction proposed, float seconds)
    {
        cache.Clear(); predictions.Clear();
        int ms = Millis(seconds);
        if (!Possible(x, proposed)) return proposed;
        double prior = Score(x, proposed, ms, 2);
        if (prior < 0 && seconds > 14) return proposed;
        double value = Math.Max(prior, H(x)) + (seconds <= 22 ? .12 : 1.2);
        var pick = proposed;
        foreach (var a in Moves)
        {
            if (a == proposed || Skip(x, a)) continue;
            double v = Score(x, a, ms, 2);
            if (v > value) { pick = a; value = v; }
        }
        return pick;
    }
}
