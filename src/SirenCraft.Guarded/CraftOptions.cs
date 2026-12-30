using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;
using System.Diagnostics;

namespace SirenCraft.Solver;

// A decision spans a variable number of turns. Terminate the option on a
// favorable condition, repair, cash-out, loss of the cash-out route or cap.
// The outer solver still commits only the observed first action.
internal sealed class CraftOptions(CraftSpec s, HorizonModel model, int margin, AzTree tree)
{
    readonly PairedFinish proof = new(s, margin, true);
    internal readonly record struct Estimate(double Value, double Seconds, int Samples);
    internal Estimate Evaluate(CraftState x, CraftAction first, int ms, long until, int count)
    {
        if (count <= 0) return default;
        double total = 0, elapsed = 0;
        int n = 0;
        for (int i = 0; i < count; i++)
        {
            if (Stopwatch.GetTimestamp() >= until) return default;
            var rng = new Rng(44831UL + 17509UL * (ulong)i);
            var y = x;
            int left = ms;
            double start = tree.HQ(x), reward = 0, discount = 1;
            var a = first;
            for (int t = 0; t < 7; t++)
            {
                if (t > 0)
                {
                    if (y.Condition is Condition.Good or Condition.Excellent or Condition.Pliant ||
                        proof.Cash(y, left) < 0) break;
                    a = None;
                    foreach (var possible in Moves)
                    {
                        if (possible == Observe && y.Condition != Condition.GoodOmen ||
                           possible == Innovation && y.Innovation > 0 ||
                           possible == GreatStrides && y.GreatStrides > 0 ||
                           Simulator.Check(s, y, possible) != ActionError.None) continue;
                        if (proof.Cash(Simulator.Apply(s, y, possible, true, Condition.Normal), left - tree.Cost(possible)) < 0) continue;
                        a = possible; break;
                    }
                    if (a == None) break;
                }
                int dt = tree.Cost(a);
                left -= dt;
                y = Simulator.Step(s, y, a, ref rng);
                double next = tree.HQ(y);
                discount *= Math.Exp(-dt / 320000.0);
                reward += discount * (next - start);
                start = next;
                if (a is ByregotsBlessing or ImmaculateMend or MastersMend or Manipulation or TricksOfTheTrade ||
                   Simulator.IsFinished(s, y) || next >= 100) break;
            }
            double tail = model.Forecast(s, y, left, out _);
            total += tree.HQ(x) + reward + discount * (tail - start);
            elapsed += (ms - left) * .001; n++;
        }
        return new(total / n, elapsed / n, n);
    }
    static readonly CraftAction[] Moves = [Observe, Innovation, GreatStrides];

    // Waiting competes with the proposed cash-out even when the short
    // search pruned the setup. Compare on a common independent stream.
    internal bool KeepStack(CraftState x, CraftAction before, int ms, long until, AzTree.Node root)
    {
        double current = model.Forecast(s, x, ms, out double far);
        var cash = root.CashOption;
        if (cash.Samples == 0) cash = Evaluate(x, ByregotsBlessing, ms, until, 12);
        var keep = Evaluate(x, before, ms, until, cash.Samples);
        if (cash.Samples == 0 || keep.Samples == 0) return true;
        double reserve = Math.Max(current, keep.Value);
        if (root.SetupOption.Samples > 0) reserve = Math.Max(reserve, root.SetupOption.Value);
        return cash.Value <= reserve + 1.0 + 3 * far;
    }
    internal void Prepare(CraftState x, int ms, AzTree.Node node, long until)
    {
        if (node.Best?.Action != ByregotsBlessing) return;
        node.CashOption = Evaluate(x, ByregotsBlessing, ms, until, 24);
        foreach (var a in new[] { Innovation, GreatStrides, Observe })
        {
            if (a == Innovation && x.Innovation > 0 || a == GreatStrides && x.GreatStrides > 0 ||
               !node.Edges.Any(e => e.Action == a) ||
               proof.Cash(Simulator.Apply(s, x, a, true, Condition.Normal), ms - tree.Cost(a)) < 0) continue;
            var option = Evaluate(x, a, ms, until, 24);
            if (option.Value > node.SetupOption.Value) node.SetupOption = option;
        }
    }
}
