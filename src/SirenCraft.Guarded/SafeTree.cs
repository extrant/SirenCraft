using SirenCraft.Core;

namespace SirenCraft.Solver;

public sealed partial class HqSession
{
    // The tree is local to one actual turn. Siblings share a low-discrepancy stream,
    // but never read the benchmark's future rolls. The policy replans after each observation.
    private sealed class Edge(CraftAction action, double prior)
    {
        public readonly CraftAction Action = action;
        public readonly double Prior = prior;
        public int Visits;
        public double Total;
        public double Mean => (Total + 3 * Prior) / (Visits + 3);
        public readonly Dictionary<CraftState, Node> Outcomes = new();
    }

    private sealed class Node(CraftState state, float seconds, double shift)
    {
        public readonly CraftState State = state;
        public readonly float Seconds = seconds;
        public readonly double Shift = shift;
        public int Visits;
        public readonly List<Edge> Edges = new(5);
    }

    private double Hq(int q) => Reward(q) / 100;

    // A less expensive sufficient check inside simulations. Missed witnesses only restrict
    // the actions explored. All real actions are checked again by the full session shield.
    private bool Certified(Node n, CraftAction a, bool success)
    {
        var after = Simulator.Apply(spec, n.State, a, success, Condition.Normal);
        Span<CraftAction> plan = stackalloc CraftAction[28];
        return proof.Find(spec, after, plan, out int count) &&
            Fits(plan[..count], n.Seconds + ActionInfo.Of(a).Seconds);
    }

    private double EstimateAction(CraftState st, CraftAction a)
    {
        var e = planner.ValueOf(ladder, st, a);
        double score = e.Value / Math.Pow(planner.Net.TimeFactor, e.Seconds / ValueNet.TimeStep);
        double floor = ladder.Ladder![0].Gain;
        return Math.Clamp((score - floor) / (1 - floor), Hq(st.Quality), 1.0001);
    }

    private double Expand(Node n, CraftAction primary, bool root)
    {
        var st = n.State;
        double floor = Hq(st.Quality);
        if (Simulator.IsFinished(spec, st) || st.Quality >= spec.MaxQuality) return floor;
        var candidates = new Planner.Actions();
        int count = Planner.Candidates(ladder, st, ref candidates);
        var order = new List<(CraftAction Action, double Score)>(count + 3);
        var planAction = CraftAction.None;
        double projection = floor;
        if (qualityPlans != null && spec.MaxProgress - st.Progress <= spec.BaseProgress * 5 &&
            (root || st.CP <= 52))
        {
            foreach (var p in qualityPlans.Plans(st, root ? 3 : 1, remaining - n.Seconds))
            {
                double q = Hq(st.Quality + p.Gain);
                if (q > projection) { planAction = p.First; projection = q; }
            }
        }
        void Add(CraftAction action)
        {
            if (action == CraftAction.None || Simulator.Check(spec, st, action) != ActionError.None) return;
            double prior = EstimateAction(st, action);
            if (action == planAction) prior = Math.Max(prior, projection);
            order.Add((action, prior));
        }
        Add(primary);
        if (planAction != primary) Add(planAction);
        int pinned = order.Count;
        for (int i = 0; i < count; i++)
        {
            var a = candidates[i];
            if (a != primary && a != planAction) Add(a);
        }
        order.Sort(pinned, order.Count - pinned, Comparer<(CraftAction Action, double Score)>.Create(
            (a, b) => a.Score != b.Score ? b.Score.CompareTo(a.Score) : a.Action.CompareTo(b.Action)));
        int tries = 0;
        foreach (var (a, value) in order)
        {
            if (++tries > (root ? 9 : 6)) break;
            if (root ? !Allowed(st, a) :
                !Certified(n, a, true) || Simulator.SuccessRate(st, a) < 1 && !Certified(n, a, false)) continue;
            n.Edges.Add(new(a, value));
            if (n.Edges.Count >= (root ? 5 : 3)) break;
        }
        return n.Edges.Count == 0 ? floor : n.Edges.Max(e => e.Prior);
    }

    private double Simulate(Node n, int depth)
    {
        n.Visits++;
        if (n.Edges.Count == 0) return Hq(n.State.Quality);
        if (depth == 0) return n.Edges.Max(e => e.Prior);
        double best = double.NegativeInfinity;
        Edge selected = n.Edges[0];
        foreach (var edge in n.Edges)
        {
            if (edge.Visits == 0) { selected = edge; break; }
            double ucb = edge.Mean + 0.22 * Math.Sqrt(Math.Log(n.Visits + 1) / edge.Visits);
            if (ucb > best) { best = ucb; selected = edge; }
        }
        int j = ++selected.Visits;
        var a = selected.Action;
        var state = Simulator.Step(spec, n.State, a, (n.Shift + j * 0.75487766624669) % 1,
            (0.5 + n.Shift + j * 0.56984029099805) % 1, out _);
        double value;
        if (!selected.Outcomes.TryGetValue(state, out var child))
        {
            child = new Node(state, n.Seconds + ActionInfo.Of(a).Seconds,
                (n.Shift * 0.39 + 0.271828 + j * 0.61803398875) % 1);
            selected.Outcomes.Add(state, child);
            value = Expand(child, CraftAction.None, false);
        }
        else value = Simulate(child, depth - 1);
        selected.Total += value;
        return value;
    }

    private CraftAction Refine(CraftState state, CraftAction current, bool blocked, bool ending)
    {
        bool shortEnd = spec.MaxProgress - state.Progress <= 5 * spec.BaseProgress && state.CP <= 72 &&
            state.Durability <= 30 && state.InnerQuiet >= 6;
        if (!blocked && !ending && !shortEnd || Searches >= 8) return current;
        if (searchMode == HqSearchMode.Quality)
        {
            if (!ending && !blocked) return current;
            Searches++;
            var best = current;
            double value = current == CraftAction.None ? Hq(state.Quality) : EstimateAction(state, current);
            foreach (var p in qualityPlans!.Plans(state, 3, remaining))
            {
                double q = Hq(state.Quality + p.Gain);
                if (q > value + 0.005 && Allowed(state, p.First)) { best = p.First; value = q; }
            }
            return best;
        }
        Searches++;
        var root = new Node(state, 0, 0.31415926535);
        Expand(root, current, true);
        if (root.Edges.Count == 0) return current;
        if (root.Edges.Count == 1) return root.Edges[0].Action;
        int budget = shortEnd ? 96 : 48;
        for (int i = 0; i < budget; i++) Simulate(root, 5);
        Simulations += budget;
        var first = root.Edges[0];
        var chosen = first;
        foreach (var e in root.Edges)
            if (e.Visits >= 4 && e.Mean > chosen.Mean) chosen = e;
        if (first.Action == current && chosen.Mean < first.Mean + 0.015) return current;
        return chosen.Action;
    }
}
