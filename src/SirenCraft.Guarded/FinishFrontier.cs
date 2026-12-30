using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;

namespace SirenCraft.Solver;

/// <summary>Backward resource DP for guaranteed progress under Normal. One instance per craft.
/// A point gives simultaneous minimum starting resources for its route, not two independent minima.</summary>
public sealed class FinishFrontier
{
    public sealed record Point(int CP, int Durability, CraftAction First, Point? Tail);
    private readonly CraftSpec spec;
    internal ProofClock? Clock;
    private readonly Dictionary<(CraftState, int), Point[]> memo = new();
    // Do not cast new Waste Not: Primed could extend it and disable a later Prudent Synthesis.
    // Existing Waste Not is safe because its remaining duration is known.
    private static readonly CraftAction[] Moves = [BasicSynthesis,CarefulSynthesis,PrudentSynthesis,Groundwork,
        IntensiveSynthesis,MuscleMemory,RapidSynthesis,Veneration,TrainedPerfection,SteadyHand,HeartAndSoul,
        TricksOfTheTrade,Observe,MastersMend,ImmaculateMend,Manipulation];

    public FinishFrontier(CraftSpec s)
    {
        if (s.MinimumQuality != 0 || s.Ladder != null || s.Level is < 80 or > 100)
            throw new ArgumentException("Requires level 80-100 and a progress-only completion requirement.");
        spec = s;
    }

    // Project away quality, condition, CP and durability. The latter two are the output coordinates.
    private CraftState Key(in CraftState x) => new()
    {
        Step = (short)(x.Step == 1 ? 1 : 2),
        Progress = x.Progress,
        CP = (short)spec.MaxCP,
        Durability = (short)spec.MaxDurability,
        Veneration = x.Veneration,
        MuscleMemory = x.MuscleMemory,
        SteadyHand = x.SteadyHand,
        SteadyHandLeft = x.SteadyHandLeft,
        FinalAppraisal = x.FinalAppraisal,
        WasteNot = x.WasteNot,
        Manipulation = x.Manipulation,
        HeartAndSoulActive = x.HeartAndSoulActive,
        HeartAndSoulReady = x.HeartAndSoulReady,
        TrainedPerfectionActive = x.TrainedPerfectionActive,
        TrainedPerfectionReady = x.TrainedPerfectionReady
    };

    /// <summary>All non-dominated budgets for the listed action set within the horizon.
    /// Assumes Normal from the first action. Only for unfinished crafts.</summary>
    public ReadOnlySpan<Point> Budgets(in CraftState state, int horizon = 5)
    {
        if (horizon is < 1 or > 6) throw new ArgumentOutOfRangeException(nameof(horizon));
        if (state.Progress >= spec.MaxProgress) throw new ArgumentException("Already complete");
        if (memo.Count > 32000) memo.Clear();
        return Solve(Key(state), horizon);
    }

    private Point[] Solve(CraftState st, int depth)
    {
        Clock?.Check();
        var key = (st, depth);
        if (memo.TryGetValue(key, out var hit)) return hit;
        List<Point>? front = null;
        foreach (var a in Moves)
        {
            if (Simulator.Check(spec, st, a) != ActionError.None || Simulator.SuccessRate(st, a) < 1) continue;
            int cost = Simulator.CPCost(st, a), wear = Simulator.DurabilityCost(st, a);
            var next = Simulator.Apply(spec, st, a, true, Condition.Normal);
            if (next.Progress >= spec.MaxProgress)
            {
                // Durability may reach zero on the final action. Groundwork can lose half its potency.
                int need = 1;
                if (a == Groundwork && st.Progress + Simulator.ProgressGain(spec, st with { Durability = 1 }, a) < spec.MaxProgress)
                    need = wear;
                Offer(ref front, cost, need, a, null);
                if (cost == 0 && need == 1) break;
                continue;
            }
            if (depth == 1 || wear >= spec.MaxDurability) continue;
            int recovery = (st.Manipulation > 0 && a != Manipulation && !ActionInfo.Of(a).Has(ActionTraits.Free) ? 5 : 0)
                + (a == MastersMend ? 30 : a == ImmaculateMend ? spec.MaxDurability : 0);
            foreach (var tail in Solve(Key(next), depth - 1))
            {
                int cp = cost + Math.Max(0, tail.CP - (a == TricksOfTheTrade ? 20 : 0));
                // Must be alive before end-of-step regeneration. Child budgets already respect both caps.
                int durability = wear + Math.Max(1, tail.Durability - recovery);
                if (cp <= spec.MaxCP && durability <= spec.MaxDurability)
                    Offer(ref front, cp, durability, a, tail);
            }
        }
        return memo[key] = front?.ToArray() ?? [];
    }

    private static void Offer(ref List<Point>? front, int cp, int dur, CraftAction a, Point? tail)
    {
        front ??= new(4);
        foreach (var old in front) if (old.CP <= cp && old.Durability <= dur) return;
        for (int i = front.Count - 1; i >= 0; i--)
            if (cp <= front[i].CP && dur <= front[i].Durability) front.RemoveAt(i);
        front.Add(new(cp, dur, a, tail));
    }

    public bool Find(in CraftState st, Span<CraftAction> path, out int length, int horizon = 5)
    {
        length = 0;
        if (st.Progress >= spec.MaxProgress) return true;
        if (st.Durability <= 0 || path.IsEmpty) return false;
        foreach (var point in Budgets(st, Math.Min(horizon, path.Length)))
        {
            if (st.CP < point.CP || st.Durability < point.Durability) continue;
            var current = st with { Condition = Condition.Normal };
            for (Point? p = point; p != null; p = p.Tail)
            {
                if (Simulator.Check(spec, current, p.First) != ActionError.None || Simulator.SuccessRate(current, p.First) < 1)
                    throw new InvalidOperationException("Invalid DP route");
                current = Simulator.Apply(spec, current, p.First, true, Condition.Normal);
                path[length++] = p.First;
                if (current.Progress >= spec.MaxProgress) return true;
            }
            throw new InvalidOperationException("Incomplete DP route");
        }
        return false;
    }
}
