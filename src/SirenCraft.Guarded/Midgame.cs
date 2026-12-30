using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;

namespace SirenCraft.Solver;

// Price the resources using completed simulator trajectories, not independent
// minima of CP and durability. Only the next action can ever be executed.
public sealed class QualityBudget(CraftSpec s)
{
    // CPLeft and DurabilityLeft are measured at the end of the quality prefix,
    // before the final pure synthesis route. The path includes that route.
    public readonly record struct Quote(int Gain, int CPLeft, int DurabilityLeft, float Seconds, CraftAction[] Path);
    private readonly record struct Node(CraftState State, int Parent, CraftAction Move, float Seconds, double Rank);
    private readonly List<Node> nodes = new(256), layer = new(512);
    private readonly HashSet<CraftState> seen = new();
    private static readonly CraftAction[] Touches = [ByregotsBlessing,PreciseTouch,PrudentTouch,PreparatoryTouch,
        BasicTouch,StandardTouch,AdvancedTouch,RefinedTouch,TrainedFinesse,Innovation,GreatStrides,QuickInnovation,
        TrainedPerfection,TricksOfTheTrade,DelicateSynthesis,Observe,MastersMend,ImmaculateMend,Manipulation,
        Veneration,CarefulSynthesis,Groundwork,PrudentSynthesis,BasicSynthesis];
    private static readonly CraftAction[] End = [BasicSynthesis, CarefulSynthesis, PrudentSynthesis, Groundwork];

    private bool Tail(CraftState x, Span<CraftAction> path, out int count)
    {
        count = 0;
        if (x.Progress >= s.MaxProgress) return true;
        if (x.Durability <= 0) return false;
        x.Condition = Condition.Normal;
        foreach (var a in End)
        {
            if (Simulator.Check(s, x, a) != ActionError.None ||
                Simulator.Apply(s, x, a, true, Condition.Normal).Progress < s.MaxProgress) continue;
            path[count++] = a;
            return true;
        }
        var table = ReserveTable.Get(s);
        return table != null && table.Route(s, x, path, out count);
    }

    // Known next conditions are taken exactly; otherwise forecast Normal.
    internal static CraftState Forecast(CraftSpec s, CraftState x, CraftAction a)
    {
        int k = Simulator.NextConditionOdds(s, x, a).IndexOf(1d);
        return Simulator.Apply(s, x, a, true, k < 0 ? Condition.Normal : (Condition)k);
    }

    public readonly record struct Result(int Gain, int CPAtEnd, int DurabilityAtEnd, float Seconds, CraftAction[] Path);

    // Offline analysis: reprice the union of plans on every requested budget.
    // Always replay: an earlier full-potency Groundwork might end the craft too soon.
    public Result?[] ProjectGrid(CraftState state, IReadOnlyList<(int CP, int Durability)> budgets,
        int depth = 12, int width = 192, float seconds = float.PositiveInfinity)
    {
        var results = new Result?[budgets.Count];
        var starts = new CraftState[budgets.Count];
        var paths = new List<CraftAction[]>();
        for (int i = 0; i < budgets.Count; i++)
        {
            var (cp, d) = budgets[i];
            if (cp < 0 || cp > s.MaxCP || d < 1 || d > s.MaxDurability) throw new ArgumentOutOfRangeException(nameof(budgets));
            starts[i] = state with { CP = (short)cp, Durability = (short)d };
            if (Project(starts[i], depth, width, seconds) is { } q) paths.Add(q.Path);
        }
        for (int i = 0; i < starts.Length; i++)
            foreach (var path in paths)
            {
                var y = starts[i];
                float time = 0;
                for (int j = 0; j < path.Length; j++)
                {
                    var a = path[j];
                    if (Simulator.Check(s, y, a) != ActionError.None || Simulator.SuccessRate(y, a) < 1) break;
                    time += ActionInfo.Of(a).Seconds;
                    if (time > seconds) break;
                    y = Forecast(s, y, a);
                    if (!Simulator.IsFinished(s, y)) continue;
                    int gain = y.Quality - state.Quality;
                    if (y.Progress >= s.MaxProgress && gain > 0 &&
                        (results[i] is not { } old || gain > old.Gain || gain == old.Gain && time < old.Seconds))
                        results[i] = new(gain, y.CP, y.Durability, time, path[..(j + 1)]);
                    break;
                }
            }
        return results;
    }

    public Quote? Project(CraftState start, int depth = 9, int width = 32, float seconds = float.PositiveInfinity)
    {
        if (depth is < 1 or > 14 || width is < 1 or > 256 || s.Level != 100 || s.MinimumQuality != 0 ||
            Simulator.IsFinished(s, start)) throw new ArgumentException();
        nodes.Clear();
        nodes.Add(new(start, -1, None, 0, 0));
        int begin = 0;
        Span<CraftAction> tail = stackalloc CraftAction[48];
        Quote? best = null;
        for (int step = 0; step < depth && begin < nodes.Count; step++)
        {
            layer.Clear();
            seen.Clear();
            for (int i = begin; i < nodes.Count; i++)
            {
                var p = nodes[i];
                var x = p.State;
                foreach (var a in Touches)
                {
                    int left = s.MaxProgress - x.Progress;
                    if (a == Innovation && x.Innovation > 1 || a == GreatStrides && x.GreatStrides > 0 ||
                       a == StandardTouch && x.Combo != Combo.BasicTouch ||
                       a == RefinedTouch && x.Combo != Combo.BasicTouch ||
                       a == Observe && x.Combo == Combo.Observe ||
                       a == Veneration && (x.Veneration > 0 || left < 2 * s.BaseProgress) ||
                       a is MastersMend or ImmaculateMend && x.Durability > 20 ||
                       a == Manipulation && (x.Manipulation > 0 || step > 1) ||
                       Simulator.Check(s, x, a) != ActionError.None) continue;
                    float time = p.Seconds + ActionInfo.Of(a).Seconds;
                    if (time > seconds) continue;
                    var y = Forecast(s, x, a);
                    if (y.Progress < s.MaxProgress && y.Durability <= 0) continue;
                    int gain = y.Quality - start.Quality;
                    if (gain > (best?.Gain ?? 0) && Tail(y, tail, out int n))
                    {
                        float elapsed = time;
                        foreach (var f in tail[..n]) elapsed += ActionInfo.Of(f).Seconds;
                        if (elapsed <= seconds)
                        {
                            var path = new CraftAction[step + 1 + n];
                            tail[..n].CopyTo(path.AsSpan(step + 1));
                            path[step] = a;
                            for (int j = step - 1, k = i; j >= 0; j--) { path[j] = nodes[k].Move; k = nodes[k].Parent; }
                            best = new(gain, y.CP, y.Durability, elapsed, path);
                            if (y.Quality == s.MaxQuality) return best;
                        }
                    }
                    if (step + 1 == depth || Simulator.IsFinished(s, y) || !seen.Add(y)) continue;
                    // Ranking prunes the beam only. Never use this approximation to certify completion.
                    double rank = gain / (double)s.BaseQuality + .024 * y.CP + .052 * (y.Durability + y.Manipulation * 5)
                        + .58 * y.InnerQuiet + (y.GreatStrides > 0 ? 1.4 : 0) + .26 * y.Innovation +
                        (y.TrainedPerfectionReady || y.TrainedPerfectionActive ? .8 : 0)
                        + .19 * (y.Progress - start.Progress) / s.BaseProgress;
                    layer.Add(new(y, i, a, time, rank));
                }
            }
            begin = nodes.Count;
            layer.Sort(static (a, b) => b.Rank.CompareTo(a.Rank));
            for (int i = 0; i < Math.Min(width, layer.Count); i++) nodes.Add(layer[i]);
        }
        return best;
    }
}

public sealed partial class HqSession
{
    /// <summary>Choose once before crafting. Null means no verified opening.
    /// Ordinary crafts keep the previous policy if it can already start.
    /// The live session is fresh so preflight cannot influence its search cache.</summary>
    public static HqSession? Prepare(Recipe r, CraftSpec s, Planner planner, SetupPolicy policy)
    {
        HqSession Create(HqSearchMode mode) =>
            new(r, s, planner, null, 0, s.Expert ? .05f : .5f, mode: mode, policy: policy);
        Span<CraftAction> path = stackalloc CraftAction[48];
        var start = Simulator.Initial(s);
        if (!s.Expert && Create(HqSearchMode.Policy).TryFinish(start, path, out _))
            return Create(HqSearchMode.Policy);
        return Create(HqSearchMode.Midgame).TryFinish(start, path, out _)
            ? Create(HqSearchMode.Midgame) : null;
    }

    private QualityBudget? middle;
    public int Projections { get; private set; }
    public int Redirects { get; private set; }
    public int TableUses { get; private set; }
    public int Allocations { get; private set; }

    private CraftAction Balance(CraftState x, CraftAction current)
    {
        int need = spec.MaxProgress - x.Progress;
        if (searchMode == HqSearchMode.Exchange && !spec.Expert)
            return Exchange(x, current, need);
        if (!spec.Expert && x.Step > 1 && need >= 9 * spec.BaseProgress && x.MuscleMemory == 0 &&
            x.Veneration > 0 && x.Condition == Condition.Normal && x.MaterialMiracleMs == 0 &&
            current is Observe or BasicSynthesis or CarefulSynthesis or Groundwork or PrudentSynthesis &&
            ReserveTable.Get(spec) is { } t)
        {
            int cp = t.MinCP(x, need);
            if (cp >= 0 && x.CP - cp < 95)
            {
                // CP surplus after re-optimising the finish at the actual remaining durability.
                int Price(CraftAction a)
                {
                    if (Simulator.Check(spec, x, a) != ActionError.None) return int.MinValue;
                    var y = Simulator.Apply(spec, x, a, true, Condition.Normal);
                    int cost = t.MinCP(y, spec.MaxProgress - y.Progress);
                    return cost < 0 ? int.MinValue : y.CP - cost;
                }
                int best = Price(current);
                var move = current;
                foreach (var a in Spend)
                {
                    int v = Price(a);
                    if (v > best && Allowed(x, a)) { best = v; move = a; }
                }
                if (move != current) { Allocations++; return move; }
            }
        }
        if (current == None || x.Step <= 1 || x.FinalAppraisal > 0 || x.MaterialMiracleMs > 0 ||
            x.CP < 14 || x.CP > 195 || x.Durability > 55 || Projections >= 6 ||
            need > (spec.Expert ? 4 : 18) * spec.BaseProgress ||
            x.InnerQuiet < 3 && x.Durability > 20 ||
            current is not (ByregotsBlessing or Observe or BasicSynthesis or CarefulSynthesis or
                Groundwork or PrudentSynthesis or DelicateSynthesis or HastyTouch or TrainedFinesse)) return current;
        Projections++;
        var quote = (middle ??= new(spec)).Project(x, 8, 24, remaining);
        if (quote is not { } q || q.Path[0] == current) return current;
        double projected = Hq(x.Quality + q.Gain);
        var now = QualityBudget.Forecast(spec, x, current);
        double baseline = now.Progress >= spec.MaxProgress ? Hq(now.Quality) : EstimateAction(x, current);
        if (projected > baseline + .025 && Allowed(x, q.Path[0]))
        {
            Redirects++;
            return q.Path[0];
        }
        return current;
    }
    private static readonly CraftAction[] Income = [IntensiveSynthesis,TricksOfTheTrade,RapidSynthesis,
        PrudentSynthesis,Groundwork,CarefulSynthesis,BasicSynthesis,Veneration,ImmaculateMend];

    private CraftAction Exchange(CraftState x, CraftAction current, int need)
    {
        if (x.Step == 1 || x.MuscleMemory > 0 || x.MaterialMiracleMs > 0 || x.Manipulation > 0 ||
            x.FinalAppraisal > 0 || spec.MaxProgress < 35 * spec.BaseProgress ||
            ReserveTable.Get(spec) is not { } t) return current;
        if (need >= 7 * spec.BaseProgress && x.InnerQuiet <= 3 && x.WasteNot == 0 &&
            current is not (TrainedPerfection or MaterialMiracle or HeartAndSoul or FinalAppraisal))
        {
            int min = t.MinCP(x, need);
            if (min < 0 || x.CP - min > 145) return current;
            // A saved CP only has value jointly with the durability left after the move.
            double Value(CraftAction a)
            {
                if (a == None || Simulator.Check(spec, x, a) != ActionError.None ||
                    a == Veneration && x.Veneration > 0 ||
                    a == ImmaculateMend && x.Durability > 15) return -10000;
                double p = Simulator.SuccessRate(x, a);
                double sum = 0;
                for (int i = 0; i < (p == 1 ? 1 : 2); i++)
                {
                    var y = Simulator.Apply(spec, x, a, i == 0, Condition.Normal);
                    int cost = t.MinCP(y, spec.MaxProgress - y.Progress);
                    if (cost < 0) return -10000;
                    double surplus = y.CP - cost;
                    double q = (y.Quality - x.Quality) / (double)spec.BaseQuality;
                    sum += (i == 0 ? p : 1 - p) * (surplus + q * 15 + 4 * (y.InnerQuiet - x.InnerQuiet)
                        + .45 * (y.Progress - x.Progress) / spec.BaseProgress);
                }
                return sum;
            }
            double best = Value(current);
            var move = current;
            foreach (var a in Income)
            {
                double value = Value(a);
                if (value > best + 2 && Allowed(x, a)) { best = value; move = a; }
            }
            if (move != current) { Allocations++; return move; }
        }
        if (Projections >= 9 || need > 12 * spec.BaseProgress || x.CP < 18 || x.CP > 255 || x.Durability > 65 ||
            x.InnerQuiet < 2 || current is not (Observe or BasicSynthesis or CarefulSynthesis or HastyTouch
                or Groundwork or ByregotsBlessing or PrudentSynthesis or TrainedFinesse)) return current;
        Projections++;
        var search = middle ??= new(spec);
        var plan = search.Project(x, 10, 36, remaining);
        if (plan is not { } q || q.Path[0] == current) return current;
        double projected = Hq(x.Quality + q.Gain);
        if (projected < .28 || projected - Hq(x.Quality) < .06) return current;
        var next = QualityBudget.Forecast(spec, x, current);
        double follow = Hq(next.Quality);
        if (!Simulator.IsFinished(spec, next))
        {
            var alt = search.Project(next, 9, 36, remaining - ActionInfo.Of(current).Seconds);
            follow = Hq(next.Quality + (alt?.Gain ?? 0));
        }
        if (projected > follow + .08 && (projected >= .999 || projected > EstimateAction(x, current) - .03)
            && Allowed(x, q.Path[0]))
        {
            Redirects++;
            return q.Path[0];
        }
        return current;
    }
    private static readonly CraftAction[] Spend = [Groundwork, CarefulSynthesis, PrudentSynthesis, BasicSynthesis];
}
