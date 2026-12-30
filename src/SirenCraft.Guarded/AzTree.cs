using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;
using System.Diagnostics;

namespace SirenCraft.Solver;

// Single-player chance tree. A child is specific to the observed condition
// AND the success of the action. Simulations never consume the craft RNG.
internal sealed class AzTree(CraftSpec s, AzModel net, int margin)
{
    internal sealed class Edge(CraftAction a, double prior)
    {
        internal readonly CraftAction Action = a;
        internal readonly double Prior = prior;
        internal int Visits;
        internal double Sum;
        internal double Q => Sum / Math.Max(1, Visits);
        internal Dictionary<CraftState, Node>? Children;
    }
    internal sealed class Node
    {
        internal readonly List<Edge> Edges = new(12);
        internal int Visits;
        internal double Mass, Value;
        internal CraftOptions.Estimate CashOption, SetupOption;
        internal Edge? Best => Edges.MaxBy(e => e.Visits);
    }

    readonly PairedFinish proof = new(s, margin, true);
    internal static bool Eligible(CraftSpec s, CraftState x, int ms) =>
        x.Progress < s.MaxProgress && x.Quality < s.MaxQuality && x.Durability is > 0 and <= 45 &&
        x.CP <= 125 && x.Manipulation <= 2 && x.FinalAppraisal == 0 && x.MaterialMiracleMs == 0 &&
        ms >= 6000 && s.MaxProgress - x.Progress <= 6 * s.BaseProgress;
    internal int Cost(CraftAction a) => (int)(ActionInfo.Of(a).Seconds * 1000) + margin;
    internal double HQ(CraftState x) => CraftFactory.HqPercent(x.Quality, s.MaxQuality);
    // Integrate the entire learned distribution over both chance variables.
    // Penalize downside semideviation. Rollout and this test must agree.
    internal double Conservative(CraftState x, int ms, CraftAction a)
    {
        double mean = 0, down = 0, success = Simulator.SuccessRate(x, a);
        var odds = Simulator.NextConditionOdds(s, x, a);
        Span<double> p = stackalloc double[AzModel.Out];
        double reference = net.Predict(s, x, ms, p);
        ms -= Cost(a);
        for (int b = 0; b < (success < 1 ? 2 : 1); b++)
            for (int c = 0; c < odds.Length; c++)
            {
                if (odds[c] <= 0) continue;
                var y = Simulator.Apply(s, x, a, b == 0, (Condition)c);
                double weight = (b == 0 ? success : 1 - success) * odds[c];
                double current = HQ(y);
                if (y.Progress >= s.MaxProgress || current >= 100)
                {
                    mean += weight * current;
                    down += weight * Math.Pow(Math.Max(0, reference - current), 2);
                    continue;
                }
                net.Predict(s, y, ms, p);
                for (int j = 0; j < AzModel.B; j++)
                {
                    double v = Math.Min(100, current + AzModel.Grid[j]), mass = weight * p[AzModel.A + j];
                    mean += mass * v;
                    down += mass * Math.Pow(Math.Max(0, reference - v), 2);
                }
            }
        return mean - .25 * Math.Sqrt(down);
    }
    internal bool Safe(CraftState x, CraftAction a, int ms)
    {
        if (a == None || a == HastyTouch && x.Expedience > 0 || Simulator.Check(s, x, a) != ActionError.None) return false;
        int left = ms - Cost(a);
        return proof.CanFinish(Simulator.Apply(s, x, a, true, Condition.Normal), left) &&
            (Simulator.SuccessRate(x, a) >= 1 || proof.CanFinish(Simulator.Apply(s, x, a, false, Condition.Normal), left));
    }

    Node Expand(CraftState x, int ms)
    {
        var node = new Node();
        Span<double> p = stackalloc double[AzModel.Out];
        node.Value = Math.Max(proof.Cash(x, ms), net.Predict(s, x, ms, p));
        foreach (ref readonly var info in ActionInfo.All)
        {
            var a = info.Action;
            if (a is FinalAppraisal or MaterialMiracle or SteadyHand || !Safe(x, a, ms)) continue;
            // Small uniform floor for moves unseen in the previous policy.
            double prior = p[(int)a] + .012;
            node.Edges.Add(new(a, prior));
            node.Mass += prior;
        }
        return node;
    }

    internal CraftAction Policy(CraftState x, int ms) => Continuation.Choose(s, proof, margin, x, ms);
    double Roll(CraftState x, int ms, ref Rng rng)
    {
        for (int i = 0; i < 12 && x.Progress < s.MaxProgress && x.Quality < s.MaxQuality; i++)
        {
            var a = Policy(x, ms);
            if (a == None) break;
            x = Simulator.Step(s, x, a, ref rng);
            ms -= Cost(a);
        }
        return HQ(x);
    }
    double Visit(Node node, CraftState x, int ms, int depth, ref Rng rng)
    {
        if (depth >= 10 || node.Edges.Count == 0) return node.Value;
        Edge selected = node.Edges[0];
        if (depth == 0 && node.Visits < node.Edges.Count) selected = node.Edges[node.Visits];
        else
        {
            double u = 13 * Math.Sqrt(1 + node.Visits) / node.Mass, best = double.NegativeInfinity;
            foreach (var e in node.Edges)
            {
                double score = (e.Visits > 0 ? e.Q : node.Value - 2) + u * e.Prior / (1 + e.Visits);
                if (score > best) { selected = e; best = score; }
            }
        }
        ms -= Cost(selected.Action);
        var y = Simulator.Step(s, x, selected.Action, ref rng);
        double value;
        if (y.Progress >= s.MaxProgress || y.Quality >= s.MaxQuality) value = HQ(y);
        else
        {
            var children = selected.Children ??= new();
            if (!children.TryGetValue(y, out var child))
            {
                child = Expand(y, ms);
                children.Add(y, child);
                value = .32 * child.Value + .68 * Roll(y, ms, ref rng);
            }
            else value = Visit(child, y, ms, depth + 1, ref rng);
        }
        node.Visits++; selected.Visits++; selected.Sum += value;
        return value;
    }
    internal Node? Search(CraftState x, int ms, int sims, long until = long.MaxValue, ulong random = 77237)
    {
        var root = Expand(x, ms);
        if (root.Edges.Count == 0) return null;
        var rng = new Rng(random);
        for (int i = 0; i < sims; i++)
        {
            if (Stopwatch.GetTimestamp() >= until) return null;
            Visit(root, x, ms, 0, ref rng);
        }
        if (Stopwatch.GetTimestamp() >= until || root.Visits < root.Edges.Count) return null;
        foreach (var e in root.Edges) e.Children = null;
        return root;
    }

    // Independent paired recheck after PUCT selection reduces winner's bias.
    internal double Compare(CraftState x, int ms, CraftAction before, CraftAction after, long until)
    {
        double sum = 0, sq = 0;
        const int count = 32;
        for (int i = 0; i < count; i++)
        {
            if (Stopwatch.GetTimestamp() >= until) return double.NegativeInfinity;
            var rng = new Rng(90375UL + 13579UL * (ulong)i);
            var other = rng;
            double d = Roll(Simulator.Step(s, x, after, ref rng), ms - Cost(after), ref rng)
                    - Roll(Simulator.Step(s, x, before, ref other), ms - Cost(before), ref other);
            sum += d; sq += d * d;
        }
        double mean = sum / count;
        return mean - 1.5 * Math.Sqrt(Math.Max(0, sq / count - mean * mean) / (count - 1));
    }
}
