using SirenCraft.Core;
using SirenCraft.Solver.Legacy90;
using static SirenCraft.Core.CraftAction;

namespace SirenCraft.Solver;

/// <summary>旧高难分档收藏品，一炉一会话。仅依赖上游 expert.net。</summary>
public sealed class LegacyCollectable
{
    private readonly Advisor advisor;
    private readonly Planner planner;
    private readonly CraftSpec finish, first, top, ladder;
    public bool NetworkLed { get; }
    public int FloorMoves { get; private set; }
    public int Direct { get; private set; }
    private readonly FinishPlan finder = new();
    private readonly SafetyTree tree;
    private readonly GradeReverse inverse;
    private readonly ProgressBeam beam;
    private GradeReverse.Line? follow;
    private readonly List<Choice> choices = new(8);
    private readonly Dictionary<Condition, CraftAction[]> yes = new(), no = new();
    private CraftAction[] saved = new CraftAction[28], spare = new CraftAction[28], failure = new CraftAction[28];
    private int count, bad, turns, busy;
    private (CraftState State, int Charges, Choice Choice)? opening;
    public int OpeningHits { get; private set; }
    public int Protected { get; private set; }
    public int Raised { get; private set; }
    public int Rescued { get; private set; }
    public int Repriced { get; private set; }

    private LegacyCollectable(Planner original, Recipe r, CraftSpec s, Tuning? tuning)
    {
        finish = s.With(goal: 0);
        first = s.With(goal: s.Tiers.Low);
        top = s.With(goal: s.Tiers.High);
        // Choose once before crafting. Use the same model for both branches.
        var initial = Simulator.Initial(s);
        float Chance(CraftSpec target)
        {
            var e = original.Best(target, initial).Estimate;
            return Math.Clamp(e.Value / MathF.Pow(original.Net.TimeFactor,
                e.Seconds / ValueNet.TimeStep), 0, 1);
        }
        NetworkLed = Chance(top) >= .80f && Chance(first) >= .99f;
        planner = NetworkLed ? original : new Planner(original.Net)
        { LegacyFinish = true, Inner = original.Inner };
        var user = tuning ?? new Tuning();
        advisor = new Advisor(planner, r, s, s.Tiers.High, tuning: user with
        {
            SafeBelow = user.SafeBelow ?? 10,
            Pace = user.Pace ?? (NetworkLed ? .02f : 0f)
        });
        ladder = s.With(goal: s.Tiers.High, ladder:
            [(s.With(goal: s.Tiers.Low), 1f / 3), (s.With(goal: s.Tiers.Mid), 1f / 3), (top, 1f / 3)]);
        tree = new(finish, new FinishFrontier(finish));
        inverse = new(finish, s.Tiers.High);
        beam = new(finish);
    }

    /// <summary>为一炉创建独立会话。不适用或预算内未找到确定完工路线时返回 null。</summary>
    public static LegacyCollectable? Prepare(GameData data, Planner planner, Recipe r, CraftSpec s,
        Tuning? tuning = null)
    {
        if (s.Level != 90 || !s.Expert || !r.ExpertFlag || !r.Collectable || r.Mission != 0 ||
            r.MissionSeconds != 0 || r.TiersArePercent || r.RequiredQuality != 0 || r.MaxAdjustLevel != 0 ||
            data.LevelRow(r, 90).Level != 90 || r.TierWorth.Low <= 0 || r.TierWorth.Low > r.TierWorth.Mid ||
            r.TierWorth.Mid > 100 || s.Ladder != null || s.Tiers.Low <= 0 || s.Tiers.Low >= s.Tiers.Mid ||
            s.Tiers.Mid >= s.Tiers.High || s.Tiers.High > s.MaxQuality) return null;
        var session = new LegacyCollectable(planner, r, s, tuning);
        var x = Simulator.Initial(s);
        if (!session.finder.Find(session.finish, x, session.saved, out session.count)) return null;
        return session.HasFallback(x) ? session : null;
    }

    /// <summary>在后台准备会话并缓存首步。局面或图纸数不一致时重新计算。</summary>
    public static Task<LegacyCollectable?> PrepareWarmAsync(GameData data, Planner planner,
        Recipe recipe, CraftSpec spec, Tuning? tuning = null, int delineations = int.MaxValue,
        CancellationToken cancellation = default) => Task.Run(() =>
    {
        var session = Prepare(data, planner, recipe, spec, tuning);
        if (session == null) return null;
        var x = Simulator.Initial(spec);
        session.opening = (x, delineations, session.advisor.Ranked(x, delineations, session.choices));
        cancellation.ThrowIfCancellationRequested();
        return session;
    }, cancellation);

    private bool Replay(CraftState x, ReadOnlySpan<CraftAction> route)
    {
        foreach (var a in route)
        {
            if (Simulator.Check(finish, x, a) != ActionError.None || Simulator.SuccessRate(x, a) != 1) return false;
            x = Simulator.Apply(finish, x, a, true, Condition.Normal);
            if (x.Progress >= finish.MaxProgress) return true;
            if (x.Durability <= 0) return false;
        }
        return false;
    }

    /// <summary>核对最近一次选招为指定后继保存的路线。调用者应串行使用会话。</summary>
    public bool HasFallback(CraftState x) => x.Progress >= finish.MaxProgress ||
        Replay(x, yes.TryGetValue(x.Condition, out var hit) ? hit : saved.AsSpan(0, count)) ||
        Replay(x, no.TryGetValue(x.Condition, out var miss) ? miss : failure.AsSpan(0, bad));

    private bool Resume(CraftState x)
    {
        if (yes.TryGetValue(x.Condition, out var a)) { count = a.Length; a.CopyTo(saved, 0); }
        if (no.TryGetValue(x.Condition, out var b)) { bad = b.Length; b.CopyTo(failure, 0); }
        yes.Clear();
        no.Clear();
        bool found = Replay(x, saved.AsSpan(0, count));
        if (!found && bad > 0)
        {
            (saved, failure) = (failure, saved);
            count = bad;
            found = Replay(x, saved.AsSpan(0, count));
        }
        bad = 0;
        return found || finder.Find(finish, x, saved, out count);
    }

    private float Probability(Estimate e) => Math.Clamp(e.Value /
        MathF.Pow(planner.Net.TimeFactor, e.Seconds / ValueNet.TimeStep), 0, 1);

    private double Value(CraftState x, CraftAction a)
    {
        if (NetworkLed && x.Quality < first.MinimumQuality) return Probability(planner.ValueOf(first, x, a));
        return .7 * Probability(planner.ValueOf(top, x, a)) + .3 * Probability(planner.ValueOf(ladder, x, a));
    }

    private CraftAction Decide(CraftState x, int charges, CancellationToken stop)
    {
        if (Simulator.IsFinished(finish, x) || !Resume(x)) return None;
        if (++turns >= 220 || stop.IsCancellationRequested) return Close();
        Choice best;
        if (opening is { } old && old.State == x && old.Charges == charges)
        {
            best = old.Choice;
            OpeningHits++;
        }
        else best = advisor.Ranked(x, charges, choices);
        opening = null;
        var prior = best.Action;
        bool paper = Advisor.SpecialistUses(x) <= charges;
        bool Safe(CraftAction a, bool success, CraftAction[] path, out int n)
        {
            var y = Simulator.Apply(finish, x, a, success, Condition.Normal);
            n = 0;
            if (y.Progress >= finish.MaxProgress) return true;
            if (y.Durability <= 0) return false;
            if (NetworkLed && paper)
            {
                // Revalidate the remaining route separately for a hit and a miss.
                int skip = count > 0 && saved[0] == a ? 1 : 0;
                var suffix = saved.AsSpan(skip, count - skip);
                if (Replay(y, suffix))
                {
                    suffix.CopyTo(path);
                    n = suffix.Length;
                    return true;
                }
            }
            if (finder.Find(finish, y, path, out n)) return true;
            if (a != prior || !paper || stop.IsCancellationRequested) return false;
            if (y.CP >= 18 && beam.Find(y, path, out n)) { Protected++; return true; }
            n = 0;
            return tree.Cover(x, a, success, success ? yes : no);
        }
        bool Accept(CraftAction a)
        {
            yes.Clear();
            no.Clear();
            bad = 0;
            if (a == None || Simulator.Check(finish, x, a) != ActionError.None ||
                charges <= 0 && ActionInfo.Of(a).Has(ActionTraits.Specialist) ||
                Simulator.SuccessRate(x, a) < 1 && !Safe(a, false, failure, out bad) ||
                !Safe(a, true, spare, out int good)) return false;
            (saved, spare) = (spare, saved);
            count = good;
            return true;
        }

        if (x.Quality < top.MinimumQuality && !stop.IsCancellationRequested)
        {
            var route = follow;
            follow = null;
            if (route == null || route.Need > x.Quality || Simulator.Check(finish, x, route.Move) != ActionError.None)
                route = inverse.Find(x);
            if (route != null && route.Move != None && Simulator.SuccessRate(x, route.Move) == 1 && Accept(route.Move))
            {
                follow = route.Tail;
                Raised++;
                return route.Move;
            }
            // While tier one is at stake, trust the strong opening policy.
            // Once secured, only reprice near-ties among the advisor's choices.
            if ((!NetworkLed || x.Quality >= first.MinimumQuality) &&
                x.Step > 1 && x.CP > 60 && choices.Count > 1 && x.GreatStrides == 0 && x.Condition != Condition.GoodOmen)
            {
                var prices = MarginalPrice.At(planner, top, x);
                // Only break near-ties when there is a material risk of missing tier one.
                if (!NetworkLed && x.Quality < first.MinimumQuality && prior != None)
                {
                    var chance = Probability(planner.ValueOf(first, x, prior));
                    if (chance < .90)
                    {
                        var alternatives = choices.Where(c => c.Action != prior && c.Value >= best.Value - .01);
                        foreach (var c in alternatives.OrderByDescending(c => Probability(planner.ValueOf(first, x, c.Action))))
                        {
                            if (Probability(planner.ValueOf(first, x, c.Action)) < chance + .02) break;
                            if (!Accept(c.Action)) continue;
                            FloorMoves++;
                            return c.Action;
                        }
                    }
                }
                double Score(Choice c) => c.Value + .22 * Math.Clamp(prices.Delta(finish, x, c.Action), -.06, .06);
                double keep = Score(best) + .001;
                foreach (var c in choices.OrderByDescending(Score))
                {
                    if (Score(c) <= keep) break;
                    if (c.Action != prior && c.Value >= best.Value - .01 && Accept(c.Action))
                    {
                        Repriced++;
                        return c.Action;
                    }
                }
            }
            if (prior != None && Simulator.Apply(finish, x, prior, true, Condition.Normal).Progress >= finish.MaxProgress)
            {
                double now = Value(x, prior);
                if (x.CP <= 140 && x.Durability <= 35)
                {
                    var chances = new List<(CraftAction Action, double Chance)>();
                    foreach (var a in Salvage)
                    {
                        if (a == prior || a == HastyTouch && x.Expedience > 0 ||
                            Simulator.Check(finish, x, a) != ActionError.None) continue;
                        double chance = inverse.Opportunity(x, a);
                        if (chance > now + .01) chances.Add((a, chance));
                    }
                    foreach (var item in chances.OrderByDescending(z => z.Chance))
                        if (Accept(item.Action)) return item.Action;
                }
                var quality = Alternative(x, prior, now + .01, true, Accept);
                if (quality != None) return quality;
            }
        }
        if (Accept(prior))
        {
            Direct++;
            return prior;
        }
        return Rescue();

        CraftAction Rescue()
        {
            Rescued++;
            if (!stop.IsCancellationRequested)
            {
                var other = Alternative(x, prior, 0, false, Accept);
                if (other != None) return other;
            }
            foreach (var c in choices.OrderByDescending(c => c.Value))
                if (c.Action != prior && c.Value > 0 && Accept(c.Action)) return c.Action;
            return Close();
        }
    }

    private static readonly CraftAction[] Salvage = [Observe,TricksOfTheTrade,HastyTouch,DaringTouch,
        GreatStrides,Innovation,TrainedPerfection];

    private CraftAction Alternative(CraftState x, CraftAction prior, double min, bool touch, Func<CraftAction, bool> accept)
    {
        var pool = new List<(CraftAction Action, double Value)>();
        foreach (ref readonly var info in ActionInfo.All)
        {
            var a = info.Action;
            if (a is None or FinalAppraisal || a == prior || a == HastyTouch && x.Expedience > 0 ||
                touch && !info.Has(ActionTraits.Quality) || Simulator.Check(finish, x, a) != ActionError.None) continue;
            double v = Value(x, a);
            if (v > min) pool.Add((a, v));
        }
        foreach (var c in pool.OrderByDescending(c => c.Value))
            if (accept(c.Action)) return c.Action;
        return None;
    }

    private CraftAction Close()
    {
        yes.Clear();
        no.Clear();
        bad = 0;
        if (count == 0) return None;
        var a = saved[0];
        Array.Copy(saved, 1, saved, 0, --count);
        return a;
    }

    private void Enter()
    {
        if (Interlocked.Exchange(ref busy, 1) != 0) throw new InvalidOperationException("同一炉不能同时计算两步");
    }

    private CraftAction Run(CraftState state, int charges, CancellationToken stop)
    {
        try { return Decide(state, charges, stop); }
        finally { Volatile.Write(ref busy, 0); }
    }

    /// <summary>每个实际局面调用一次。返回 None 时停止自动执行。</summary>
    public CraftAction Next(CraftState state, int delineations = int.MaxValue)
    {
        Enter();
        return Run(state, delineations, default);
    }

    /// <summary>后台选招。取消仅放弃可选的品质搜索，仍会尝试返回完工动作。</summary>
    public Task<CraftAction> NextAsync(CraftState state, int delineations = int.MaxValue,
        CancellationToken cancelQuality = default)
    {
        Enter();
        return Task.Run(() => Run(state, delineations, cancelQuality));
    }
}
