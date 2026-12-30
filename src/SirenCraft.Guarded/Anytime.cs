using System.Diagnostics;
using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;
namespace SirenCraft.Solver;

public sealed partial class HqSession
{
    // This storage must never alias the scratch routes in the interruptible
    // proof. A recommendation is published only after BOTH copies are valid.
    private sealed class Incumbent
    {
        internal readonly CraftAction[] Yes = new CraftAction[48], No = new CraftAction[48];
        internal readonly FinishPlan Fast = new();
        internal CraftState State;
        internal CraftAction Action;
        internal int Success, Failure;
        internal float Score, Price;
    }
    private Incumbent? safe;
    private AdvantageNet? dro, erm;
    private bool fixedProof, uncertainty;
    private bool adaptiveWork, splitSchedule, balancedSchedule;
    private long rankDeadline, hardDeadline;
    internal int RankCuts { get; private set; }
    internal int ScheduleCuts { get; private set; }
    private void CheckPhase()
    {
        if (hardDeadline == 0 || Stopwatch.GetTimestamp() < hardDeadline) return;
        ScheduleCuts++;
        proofUntil = hardDeadline;
        throw new ProofExpired();
    }
    internal int LightTurns { get; private set; }
    internal int CloseTurns { get; private set; }
    internal int ReusedTails { get; private set; }
    internal int BudgetCuts => clock?.Cuts ?? 0;
    internal int Watchdogs => clock?.Watchdogs ?? 0;
    internal int Abstentions { get; private set; }
    internal int Retained { get; private set; }
    internal int RetainedQuality { get; private set; }
    internal int PairDecisions { get; private set; }
    internal int PairOverrides { get; private set; }

    public void EnableAnytime(AzModel model, HorizonModel time, AdvantageNet robust, AdvantageNet average,
        bool audit = false, int budgetMs = 160, bool paired = true, bool fixedWork = false, bool uncertain = false, bool allocate = false, bool split = false, bool balanced = false)
    {
        EnableOptions(model, time, audit, budgetMs);
        if (az == null) return;
        safe = new();
        adaptiveWork = allocate;
        splitSchedule = split || balanced;
        balancedSchedule = balanced;
        fixedProof = fixedWork || allocate;
        uncertainty = uncertain;
        if (paired) { dro = robust; erm = average; }
    }

    private bool CheckTail(CraftState x, CraftAction action, bool success, ReadOnlySpan<CraftAction> route)
    {
        var y = Simulator.Apply(spec, x, action, success, Condition.Normal);
        if (!Fits(route, ActionInfo.Of(action).Seconds)) return false;
        return y.Progress >= spec.MaxProgress || y.Durability > 0 && Replay(y, route);
    }

    private void AllocateProof(in CraftState x, CraftAction best)
    {
        if (!adaptiveWork || clock == null || safe == null) return;
        bool tight = proofTicks <= Stopwatch.Frequency / 20 || remaining < 60;
        float first = float.NegativeInfinity, second = first;
        foreach (var c in options)
        {
            float score = c.Value - safe.Price * c.Seconds;
            if (score > first) { second = first; first = score; }
            else if (score > second) second = score;
        }
        // If the incumbent already covers the best action, extra proof work
        // matters chiefly when two alternatives are close. Preserve the
        // full ceiling if we still lack a witness or a stochastic arm is close.
        bool covered = safe.Action == best && best != None;
        bool close = first - second < .004f;
        if (covered && !close)
        {
            LightTurns++;
            clock.Allocate(tight ? 4096 : 98304, tight ? 4096 : 32768);
        }
        else if (safe.Action != None && (covered || first - safe.Score < .002f))
        {
            CloseTurns++;
            clock.Allocate(tight ? 24576 : 393216, tight ? 8192 : 49152);
        }
        else if (tight && x.InnerQuiet < 4 && x.CP > 150)
            clock.Allocate(65536, 8192);
    }

    private void Remember(CraftState x, CraftAction a, ReadOnlySpan<CraftAction> yes, ReadOnlySpan<CraftAction> no)
    {
        if (safe == null || x != safe.State || a == None || turns > Limit) return;
        float value = float.NegativeInfinity;
        foreach (var c in options) if (c.Action == a) value = Math.Max(value, c.Value - safe.Price * c.Seconds);
        if (value <= safe.Score || !CheckTail(x, a, true, yes) ||
           Simulator.SuccessRate(x, a) < 1 && !CheckTail(x, a, false, no)) return;
        yes.CopyTo(safe.Yes); no.CopyTo(safe.No);
        safe.Success = yes.Length; safe.Failure = no.Length; safe.Score = value; safe.Action = a;
    }

    // First pass: re-use the old suffix when it still fits. This runs before
    // any expensive Pareto/beam proof. The ranked proof can then improve it.
    private void Seed(CraftState x, ReadOnlySpan<CraftAction> route, float price)
    {
        if (safe == null) return;
        safe.State = x; safe.Price = price;
        foreach (var c in options)
        {
            var a = c.Action;
            if (a == None || a == HastyTouch && x.Expedience > 0 || Simulator.Check(spec, x, a) != ActionError.None) continue;
            Remember(x, a, route, Simulator.SuccessRate(x, a) < 1 ? route : []);
        }
    }

    private bool QuickSuffix(CraftState x, CraftAction a, bool success, Span<CraftAction> path, out int count)
    {
        var y = Simulator.Apply(spec, x, a, success, Condition.Normal);
        return safe!.Fast.Find(spec, y, path, out count) && CheckTail(x, a, success, path[..count]);
    }

    private CraftAction OnCut(CraftState x)
    {
        if (safe == null || safe.State != x || turns > Limit || x.Quality >= spec.MaxQuality) return None;
        long until = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 500;
        int attempts = 0;
        Span<CraftAction> y = stackalloc CraftAction[48], n = stackalloc CraftAction[48];
        foreach (var c in options)
        {
            if (Stopwatch.GetTimestamp() >= until || fixedProof && attempts >= 4) break;
            var a = c.Action;
            if (c.Value - safe.Price * c.Seconds <= safe.Score || a == None || a == HastyTouch && x.Expedience > 0 ||
                Simulator.Check(spec, x, a) != ActionError.None) continue;
            attempts++;
            if (!QuickSuffix(x, a, true, y, out var ny)) continue;
            int nn = 0;
            if (Simulator.SuccessRate(x, a) < 1 && !QuickSuffix(x, a, false, n, out nn)) continue;
            Remember(x, a, y[..ny], n[..nn]);
        }
        var move = safe.Action;
        if (move == None || !CheckTail(x, move, true, safe.Yes.AsSpan(0, safe.Success)) ||
           Simulator.SuccessRate(x, move) < 1 && !CheckTail(x, move, false, safe.No.AsSpan(0, safe.Failure))) return None;
        safe.Yes.AsSpan(0, safe.Success).CopyTo(previous);
        safe.No.AsSpan(0, safe.Failure).CopyTo(failed);
        yesCount = safe.Success; noCount = safe.Failure;
        Retained++;
        if (ActionInfo.Of(move).Has(ActionTraits.Quality)) RetainedQuality++;
        return move;
    }

    private bool HoldBlessing(CraftState x, CraftAction alt, int ms, long until, AzTree.Node root)
    {
        if (durations == null) return false;
        bool keep = durations.KeepStack(x, alt, ms, until, root);
        if (Stopwatch.GetTimestamp() >= until) return true;
        if (dro == null || erm == null || x.InnerQuiet < 5) return keep;
        double one = dro.Predict(spec, x, ms, alt), two = erm.Predict(spec, x, ms, alt);
        PairDecisions++;
        // Require agreement to reverse the previous option comparison.
        bool hold = Math.Min(one, two) > 1 ? false : Math.Max(one, two) < -2 ? true : keep;
        if (uncertainty && hold != keep)
        {
            // Dispersion plus a held-out residual floor. Agreement alone is
            // misleading because both estimators were fit on the same data.
            double floor = x.CP < 56 ? 4.5 : 3.5;
            if (Math.Abs((one + two) / 2) <= floor + Math.Abs(one - two)) { Abstentions++; return keep; }
        }
        if (hold != keep) PairOverrides++;
        return hold;
    }
}
