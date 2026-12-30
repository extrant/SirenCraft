using System.Diagnostics;
using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;

namespace SirenCraft.Solver;

public sealed partial class HqSession
{
    private TailValue? tailNet;
    private bool exploreFork;
    private int budgetMs;
    internal ForkResult? Fork { get; private set; }
    public void EnableContinuation(TailValue net, int milliseconds = 12)
    {
        ArgumentNullException.ThrowIfNull(net);
        if (milliseconds is < 1 or > 50) throw new ArgumentOutOfRangeException(nameof(milliseconds));
        EnablePairedFinish();
        if (paired != null) paired = new(spec, stepMarginMs, true);
        tailNet = net;
        budgetMs = milliseconds;
    }

    // Offline only. The trial records the alternative once, then returns to
    // the unchanged guarded policy, just as the deployment decision would.
    internal void RecordAlternative() => exploreFork = true;
    private CraftAction Continue(CraftState x, CraftAction incumbent, CraftAction alternative,
                                 int ms, double shortBound, long started)
    {
        var plan = new Continuation(spec, tailNet!, paired!, stepMarginMs);
        var fork = plan.Compare(x, incumbent, alternative, ms, started, budgetMs, shortBound);
        Fork = fork;
        return exploreFork || fork.Take ? alternative : incumbent;
    }
}

internal sealed record ForkResult(int Step, CraftAction Before, CraftAction After, double ShortBound,
    double V0, double V1, double Lower, int Pairs, int Depth, int MaxSteps, int Simulated, bool Exhausted,
    bool Take, double Millis, double NetDelta, bool Supported);

/// <summary>One policy improvement per craft. Continuations use a cheap
/// constrained rollout policy and a fitted value at the horizon. Simulator
/// policy replays to the real terminal state are handled by tools/risk.</summary>
internal sealed class Continuation(CraftSpec s, TailValue net, PairedFinish check, int margin)
{
    private int Cost(CraftAction a) => (int)(1000 * ActionInfo.Of(a).Seconds) + margin;
    private long until;
    private int maxSteps, simulated;
    private bool expired;
    private bool Stop() => expired || (expired = Stopwatch.GetTimestamp() >= until);

    internal ForkResult Compare(CraftState x, CraftAction before, CraftAction after, int ms, long start, int budget, double shortBound)
    {
        until = start + Stopwatch.Frequency * budget / 1000;
        bool high = x.CP >= 56 || x.Condition is Condition.Good or Condition.Pliant ||
                  x.Innovation > 0 || x.GreatStrides > 0 || after != ByregotsBlessing;
        int depth = high ? 15 : 8, target = high ? 24 : 12;
        // Each marginal is an independent stream across samples. Within a pair
        // both paths use the exact same roll at each step, including free actions.
        Span<double> diff = stackalloc double[target];
        var master = new Rng(0x1559ab37UL + (ulong)x.Step);
        double a = 0, b = 0, netDelta = 0;
        int n = 0;
        for (; n < target && !Stop(); n++)
        {
            ulong seed = master.NextUInt64();
            double y0 = Roll(x, before, ms, depth, new Rng(seed), out double v0);
            double y1 = Roll(x, after, ms, depth, new Rng(seed), out double v1);
            if (Stop()) break;
            a += y0; b += y1; diff[n] = y1 - y0; netDelta += v1 - v0;
        }
        double lower = n < 2 ? -100 : PairedFinish.Lower(diff[..n]);
        double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        bool incomplete = expired || n != target || elapsed >= budget;
        // Reject partial evidence. In particular a slow unfavorable branch
        // cannot be dropped while keeping a fast optimistic prefix.
        // Do not promise a future setup or interrupt a multi-turn quality
        // window. Require agreement with the learned one-step return, which
        // evaluates continuation by the logged policy, not the rollout policy.
        bool supported = after == ByregotsBlessing && x.Innovation <= 1 && x.GreatStrides <= 1 &&
            before is not (GreatStrides or Innovation or Manipulation or MastersMend or ImmaculateMend);
        return new(x.Step, before, after, shortBound, n == 0 ? 0 : a / n, n == 0 ? 0 : b / n, lower, n, depth, maxSteps,
            simulated, incomplete, !incomplete && supported && netDelta > 0 && lower > (high ? 1 : .5), elapsed,
            n == 0 ? 0 : netDelta / n, supported);
    }

    private double Roll(CraftState x, CraftAction action, int ms, int depth, Rng rng, out double early)
    {
        early = 0;
        for (int i = 0; i < depth; i++)
        {
            if (Stop()) return 0;
            if (i != 0) action = Choose(x, ms);
            if (action == None) return .25 * early + .75 * CraftFactory.HqPercent(x.Quality, s.MaxQuality);
            ms -= Cost(action);
            x = Simulator.Step(s, x, action, ref rng);
            if (i == 0) early = net.Predict(s, x, ms * .001);
            maxSteps = Math.Max(maxSteps, i + 1);
            simulated++;
            if (x.Progress >= s.MaxProgress || x.Quality >= s.MaxQuality)
                return .25 * early + .75 * CraftFactory.HqPercent(x.Quality, s.MaxQuality);
        }
        return .25 * early + .75 * net.Predict(s, x, ms * .001);
    }
    // A rollout is a cheap fixed policy, not a second instance of the full
    // solver. Keep a conservative Normal synthesis suffix on both outcomes.
    private CraftAction Choose(CraftState x, int ms) => Choose(s, check, margin, x, ms);
    internal static CraftAction Choose(CraftSpec s, PairedFinish check, int margin, CraftState x, int ms)
    {
        int Cost(CraftAction a) => (int)(1000 * ActionInfo.Of(a).Seconds) + margin;
        if (ms < Cost(BasicSynthesis)) return None;
        bool Safe(CraftAction a, bool preserve = false)
        {
            if (Simulator.Check(s, x, a) != ActionError.None) return false;
            int left = ms - Cost(a);
            bool Branch(bool success)
            {
                var y = Simulator.Apply(s, x, a, success, Condition.Normal);
                return preserve ? check.Cash(y, left) >= 0 : check.CanFinish(y, left);
            }
            return Branch(true) && (Simulator.SuccessRate(x, a) >= 1 || Branch(false));
        }
        bool cash = check.Cash(x, ms) >= 0;
        bool good = x.Condition == Condition.Good;
        if (cash && (x.GreatStrides == 1 || good && (x.Innovation > 0 || x.GreatStrides > 0)))
            return ByregotsBlessing;
        if (x.Durability <= 20 && x.Condition == Condition.Pliant && x.GreatStrides == 0 &&
            Safe(ImmaculateMend, cash)) return ImmaculateMend;
        if (good && x.CP <= 90 && x.GreatStrides == 0 && Safe(TricksOfTheTrade, cash)) return TricksOfTheTrade;
        if (cash)
        {
            if (x.GreatStrides == 0 && x.Innovation != 1 && Safe(GreatStrides, true)) return GreatStrides;
            if (x.Innovation == 0 && Safe(QuickInnovation, true)) return QuickInnovation;
            if (x.Innovation == 0 && Safe(Innovation, true)) return Innovation;
            if (x.Condition == Condition.GoodOmen && Safe(Observe, true)) return Observe;
            if (x.GreatStrides == 0 && x.Innovation != 1 && !good)
            {
                var a = x.Expedience > 0 ? DaringTouch : HastyTouch;
                if (Safe(a, true)) return a;
            }
            return ByregotsBlessing;
        }
        if (x.Durability <= 15 && Safe(MastersMend)) return MastersMend;
        if (x.TrainedPerfectionReady && Safe(TrainedPerfection)) return TrainedPerfection;
        if (good && Safe(PreciseTouch)) return PreciseTouch;
        if (x.InnerQuiet == 10 && Safe(TrainedFinesse)) return TrainedFinesse;
        if (Safe(PrudentTouch)) return PrudentTouch;
        if (Safe(BasicTouch)) return BasicTouch;
        var touch = x.Expedience > 0 ? DaringTouch : HastyTouch;
        if (Safe(touch)) return touch;
        if (good && Safe(IntensiveSynthesis)) return IntensiveSynthesis;
        if (Safe(BasicSynthesis)) return BasicSynthesis;
        if (Safe(CarefulSynthesis)) return CarefulSynthesis;
        if (Safe(Groundwork)) return Groundwork;
        if (Safe(PrudentSynthesis)) return PrudentSynthesis;
        if (x.Veneration == 0 && Safe(Veneration)) return Veneration;
        return None;
    }
}
