using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;

namespace SirenCraft.Solver;

// Longer recovery search when neither the quick witness nor the exact short horizon suffices.
// Pareto prune only at equal effects. The beam cap is approximate and can miss a feasible finish.
internal sealed class ProgressBeam(CraftSpec s)
{
    private static readonly CraftAction[] Moves = [Groundwork,CarefulSynthesis,BasicSynthesis,Veneration,
        TrainedPerfection,MuscleMemory,WasteNot,WasteNot2,MastersMend,ImmaculateMend,HeartAndSoul,
        IntensiveSynthesis,TricksOfTheTrade,SteadyHand,RapidSynthesis];
    private sealed record Link(CraftState State, Link? Parent, CraftAction Action, double Score);
    private readonly Dictionary<CraftState, List<Link>> groups = new();
    private readonly List<Link> layer = new(256);
    internal ProofClock? Clock;
    private readonly Stack<List<Link>> pool = new();
    private static CraftState Effects(CraftState x) => new()
    {
        Step = (short)(x.Step == 1 ? 1 : 2),
        WasteNot = x.WasteNot,
        Manipulation = x.Manipulation,
        Veneration = x.Veneration,
        MuscleMemory = x.MuscleMemory,
        FinalAppraisal = x.FinalAppraisal,
        SteadyHand = x.SteadyHand,
        SteadyHandLeft = x.SteadyHandLeft,
        TrainedPerfectionActive = x.TrainedPerfectionActive,
        TrainedPerfectionReady = x.TrainedPerfectionReady,
        HeartAndSoulActive = x.HeartAndSoulActive,
        HeartAndSoulReady = x.HeartAndSoulReady
    };
    private static bool Dominates(in CraftState a, in CraftState b) =>
        a.Progress >= b.Progress && a.CP >= b.CP && a.Durability >= b.Durability;

    private void Offer(Link prev, CraftState x, CraftAction move)
    {
        var key = Effects(x);
        if (!groups.TryGetValue(key, out var group))
            groups.Add(key, group = pool.TryPop(out var list) ? list : new());
        foreach (var link in group) if (Dominates(link.State, x)) return;
        for (int i = group.Count - 1; i >= 0; i--) if (Dominates(x, group[i].State)) group.RemoveAt(i);
        double spare = x.Durability + 5 * x.Manipulation + Math.Min(60, 10 * (int)x.WasteNot) +
            (x.TrainedPerfectionReady || x.TrainedPerfectionActive ? 20 : 0);
        double value = x.Progress / (double)s.BaseProgress + 0.08 * x.CP + 0.16 * spare + 0.65 * x.Veneration;
        group.Add(new(x, prev, move, value));
    }
    public bool Find(CraftState state, Span<CraftAction> path, out int length)
    {
        length = 0;
        if (state.Durability <= 0 || state.Progress >= s.MaxProgress) return false;
        state.Condition = Condition.Normal;
        layer.Clear();
        layer.Add(new(state, null, None, 0));
        for (int d = 1; d <= path.Length && layer.Count > 0; d++)
        {
            foreach (var g in groups.Values) { g.Clear(); pool.Push(g); }
            groups.Clear();
            foreach (var prev in layer)
            {
                Clock?.Check();
                var x = prev.State;
                foreach (var a in Moves)
                {
                    if (a == Veneration && x.Veneration > 0 || a == SteadyHand && x.SteadyHand > 0 ||
                        (a is WasteNot or WasteNot2) && x.WasteNot > 0 ||
                        (a is MastersMend or ImmaculateMend) && x.Durability >= s.MaxDurability ||
                        Simulator.Check(s, x, a) != ActionError.None || Simulator.SuccessRate(x, a) < 1) continue;
                    var next = Simulator.Apply(s, x, a, true, Condition.Normal);
                    if (next.Progress >= s.MaxProgress)
                    {
                        length = d;
                        path[d - 1] = a;
                        int j = d - 1;
                        for (var node = prev; node.Parent != null; node = node.Parent) path[--j] = node.Action;
                        return true;
                    }
                    if (next.Durability > 0) Offer(prev, next, a);
                }
            }
            layer.Clear();
            foreach (var g in groups.Values) layer.AddRange(g);
            const int width = 96;
            if (layer.Count > width)
            {
                layer.Sort((a, b) => b.Score.CompareTo(a.Score));
                layer.RemoveRange(width, layer.Count - width);
            }
        }
        return false;
    }
}
