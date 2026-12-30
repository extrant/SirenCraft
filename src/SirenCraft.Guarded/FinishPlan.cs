using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;
namespace SirenCraft.Solver;

// A witness is a sequence of certain actions that completes progress under Normal conditions.
// It never relies on procs. No quality threshold, timer, external inputs or network errors are modelled.
public sealed class FinishPlan
{
    internal ProofClock? Clock;
    private static readonly CraftAction[] Moves = [BasicSynthesis,CarefulSynthesis,RapidSynthesis,
        SteadyHand,TrainedPerfection,Veneration,Groundwork,PrudentSynthesis,MastersMend,ImmaculateMend];
    private readonly HashSet<(CraftState, int)> failed = new();
    private int budget;
    public bool Find(CraftSpec s, CraftState state, Span<CraftAction> path, out int length)
    {
        length = 0;
        if (path.Length > 28) path = path[..28];
        if (s.MinimumQuality != 0 || s.Ladder != null) return false;
        if (state.Progress >= s.MaxProgress) return true;
        failed.Clear();
        budget = 900;
        state.Condition = Condition.Normal;
        if (Visit(s, state, path, out length)) return true;
        // The root has no previously saved route. Give the opening synthesis its own search.
        if (state.Step != 1 || path.IsEmpty || Simulator.Check(s, state, MuscleMemory) != ActionError.None) return false;
        failed.Clear();
        budget = 25000;
        return Try(s, state, MuscleMemory, path, out length);
    }
    private bool Visit(CraftSpec s, CraftState st, Span<CraftAction> path, out int length)
    {
        Clock?.Check();
        length = 0;
        if (st.Durability <= 0 || path.IsEmpty || --budget < 0 || !failed.Add((st, path.Length))) return false;
        int left = s.MaxProgress - st.Progress;
        foreach (var a in Moves)
        {
            if (a == RapidSynthesis && st.SteadyHand == 0 || a == SteadyHand && st.SteadyHand > 0 ||
                a == TrainedPerfection && (st.TrainedPerfectionActive || st.SteadyHand > 0) ||
                a == Veneration && st.Veneration > 0 ||
                a is MastersMend or ImmaculateMend && st.Durability == s.MaxDurability) continue;
            if (Simulator.Check(s, st, a) != ActionError.None || Simulator.SuccessRate(st, a) != 1) continue;
            // Cheap finish first. Try efficient actions before repeating unbuffed synthesis.
            if (a is BasicSynthesis or CarefulSynthesis && Simulator.ProgressGain(s, st, a) < left) continue;
            if (Try(s, st, a, path, out length)) return true;
        }
        foreach (var a in Last)
            if (Simulator.Check(s, st, a) == ActionError.None && Simulator.ProgressGain(s, st, a) < left &&
                Try(s, st, a, path, out length)) return true;
        return false;
    }
    private static readonly CraftAction[] Last = [CarefulSynthesis, BasicSynthesis];
    private bool Try(CraftSpec s, in CraftState st, CraftAction a, Span<CraftAction> path, out int length)
    {
        var next = Simulator.Apply(s, st, a, true, Condition.Normal);
        path[0] = a;
        length = 1;
        if (next.Progress >= s.MaxProgress) return true;
        if (!Visit(s, next, path[1..], out int tail)) return false;
        length = tail + 1;
        return true;
    }
}
