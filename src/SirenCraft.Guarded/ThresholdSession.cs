using SirenCraft.Core;

namespace SirenCraft.Solver;

/// <summary>Per craft. A hard minimum is mandatory. Collectable grades are optional,
/// so progress can be protected even below bronze in full protection mode.</summary>
public sealed partial class ThresholdSession
{
    private readonly Planner planner;
    private readonly CraftSpec finish, top, ladder;
    private readonly int depth, required;
    private readonly Advisor? baseline;
    private readonly bool adaptive;
    private readonly FinishFrontier? frontier;
    private ProgressBeam? longer;
    private SafetyTree? tree;
    private bool price;
    private HorizonModel? grade;
    private GradeReverse? inverse;
    private GradeCredit? credit;
    public int CreditVetoes { get; private set; }
    public int CreditSwitches { get; private set; }
    private bool selectiveCredit;
    private DuelModel? duel;
    public int Duels { get; private set; }
    public int AdvisorWins { get; private set; }
    public void EnableDuel(DuelModel model)
    {
        if (decisions != 0 || !selectiveCredit || credit == null) throw new InvalidOperationException();
        duel = model;
    }

    private bool Covered(CraftState x, CraftAction a)
    {
        if (a == CraftAction.None || Simulator.Check(finish, x, a) != ActionError.None) return false;
        Span<CraftAction> route = stackalloc CraftAction[28];
        for (int i = 0; i < (Simulator.SuccessRate(x, a) < 1 ? 2 : 1); i++)
        {
            var y = Simulator.Apply(finish, x, a, i == 0, Condition.Normal);
            if (y.Progress < finish.MaxProgress && (y.Durability <= 0 || !finder.Find(finish, y, route, out _))) return false;
        }
        return true;
    }
    public void EnableCredit(GradeCredit model, bool selective = false)
    {
        if (decisions != 0 || inverse == null || grade == null) throw new InvalidOperationException();
        credit = model;
        selectiveCredit = selective;
    }

    // Compare voluntary deviations only. A recommendation that doesn't
    // preserve progress always goes through the independent rescue logic.
    private bool Prefer(CraftState x, CraftAction current, CraftAction candidate, double priceEdge)
    {
        if (credit == null || current == candidate) return true;
        var cell = credit.Get(finish, x, top.MinimumQuality);
        // Preserve the established conversion policy on productive actions.
        // Gate only late, costly waiting in regions with observed misses
        // followed by a binding progress reserve.
        if (selectiveCredit && (candidate is not (CraftAction.Observe or CraftAction.FinalAppraisal)
            || current is CraftAction.Observe or CraftAction.FinalAppraisal
            || x.CP > 180 || x.Condition == Condition.GoodOmen || cell.Episodes < 32
            || cell.Miss < .04 || cell.Constraint < .015)) return true;
        double plannerEdge = Value(x, candidate) - Value(x, current);
        double netEdge = GradeValue(x, candidate) - GradeValue(x, current);
        double sparse = .15 / Math.Sqrt(cell.Episodes + 1);
        // Eligibility traces measure exposure to failure, not causal effects.
        // Increase the evidence required to change a quality plan, except
        // where the group repeatedly ran into its completion constraint.
        double penalty = .5 * cell.Changed + .15 * cell.Miss + sparse;
        double pressure = ActionInfo.Of(candidate).Has(ActionTraits.Progress) ? cell.Constraint : 0;
        double edge = .55 * plannerEdge + .45 * netEdge + .3 * priceEdge;
        if (cell.Episodes >= 32 && edge + .5 * pressure > penalty + .35 * Math.Abs(plannerEdge - netEdge))
            return true;
        CreditVetoes++;
        return false;
    }
    private GradeReverse.Line? follow;
    public int ReverseJoins { get; private set; }
    public int ChanceRescues { get; private set; }
    public void EnableReverse()
    {
        if (decisions != 0 || grade == null) throw new InvalidOperationException();
        inverse = new(finish, top.MinimumQuality);
    }
    public int GradeDecisions { get; private set; }
    public int GradeLocks { get; private set; }
    public void EnableGrade(HorizonModel model)
    {
        if (decisions != 0 || required != 0) throw new InvalidOperationException();
        if (finish.Expert) grade = model;
    }
    private double GradeValue(CraftState x, CraftAction a)
    {
        var p = Simulator.SuccessRate(x, a);
        var odds = Simulator.NextConditionOdds(finish, x, a);
        double v = 0;
        for (int b = 0; b < (p < 1 ? 2 : 1); b++)
            for (int c = 0; c < odds.Length; c++)
            {
                if (odds[c] <= 0) continue;
                var y = Simulator.Apply(finish, x, a, b == 0, (Condition)c);
                v += odds[c] * (b == 0 ? p : 1 - p) * grade!.Grade(finish, y, top.MinimumQuality);
            }
        return v;
    }
    private readonly Dictionary<Condition, CraftAction[]> yes = new(), no = new();
    public int Joins => tree?.Joins ?? 0;
    public int Branches => tree?.Branches ?? 0;
    public int Repriced { get; private set; }
    internal CraftAction InitialChoice { get; private set; }
    public void EnableTree(bool usePrices = true)
    {
        if (decisions != 0) throw new InvalidOperationException("Craft already started");
        if (!finish.Expert || finish.Level is < 80 or > 100) return;
        tree = new SafetyTree(finish, frontier ?? new FinishFrontier(finish));
        price = usePrices;
    }
    private bool guard;
    private int decisions;
    public int Recovered { get; private set; }
    public int StallChanges { get; private set; }
    public int QualityChanges { get; private set; }
    private readonly FinishPlan finder = new();
    private readonly List<Choice> choices = new(10);
    private CraftAction[] saved = new CraftAction[28], spare = new CraftAction[28];
    private CraftAction[] failure = new CraftAction[28];
    private int count, failureCount;
    public int Rescues { get; private set; }
    public int ExactSearches { get; private set; }
    public int DeadlineClosures { get; private set; }
    public int UnverifiedSteps { get; private set; }
    public int Grades => ladder.Ladder?.Length ?? 1;

    public ThresholdSession(Planner planner, CraftSpec spec, int hardMinimum, IEnumerable<int> grades,
        int depth = 2, bool scoreByQuality = false, Advisor? beforeFirstGrade = null, bool adaptive = false)
    {
        this.planner = planner;
        baseline = beforeFirstGrade;
        this.depth = Math.Max(1, depth);
        required = hardMinimum;
        finish = spec.With(goal: 0);
        this.adaptive = adaptive;
        if (adaptive && spec.Level == 100) frontier = new FinishFrontier(finish);
        if (hardMinimum < 0 || hardMinimum > spec.MaxQuality)
            throw new ArgumentOutOfRangeException(nameof(hardMinimum));
        if (required > 0)
        {
            top = ladder = spec.With(goal: required);
            return;
        }
        var levels = grades.Where(q => q > 0 && q <= spec.MaxQuality).Distinct().Order().ToList();
        if (levels.Count == 0) throw new ArgumentException("Missing grades", nameof(grades));
        int tiers = levels.Count;
        if (scoreByQuality)
            for (int p = 75; p <= 100; p += 5)
            {
                int q = spec.MaxQuality * p / 1000 * 10;
                if (q > levels[^1]) levels.Add(q);
            }
        top = spec.With(goal: levels[^1]);
        // Equal incremental value per distinct grade. In a score mission keep
        // a share for quality above gold, right through the last 5% interval.
        float gradeShare = tiers == levels.Count ? 1f : .7f;
        ladder = spec.With(goal: levels[^1], ladder: levels.Select((q, i) =>
            (spec.With(goal: q), i < tiers ? gradeShare / tiers : (1 - gradeShare) / (levels.Count - tiers))).ToArray());
    }

    // Recheck the previous witness when the bounded search misses a route.
    // Conditions can improve progress or reduce costs relative to Normal.
    private bool Replay(CraftState x)
    {
        for (int i = 0; i < count; i++)
        {
            var a = saved[i];
            if (Simulator.Check(finish, x, a) != ActionError.None || Simulator.SuccessRate(x, a) < 1) break;
            x = Simulator.Apply(finish, x, a, true, Condition.Normal);
            if (x.Progress >= finish.MaxProgress) { count = i + 1; return true; }
            if (x.Durability <= 0) break;
        }
        return false;
    }

    private bool Route(CraftState x, CraftAction[] path, out int n)
    {
        if (finder.Find(finish, x, path, out n)) return true;
        return frontier != null && x.Durability > 0 && frontier.Find(x, path, out n, 4);
    }

    // Opportunity cost of taking a lower grade now. The estimated continuation
    // value ranks alternatives only. Accept still needs both progress proofs.
    private double Value(CraftState x, CraftAction a)
    {
        double next = Probability(planner.ValueOf(top, x, a));
        double grades = Probability(planner.ValueOf(ladder, x, a));
        return .7 * next + .3 * grades;
    }

    /// <summary>Call before the first decision. The caller must decline on false.
    /// This certifies progress only, never a minimum quality or a wall-clock limit.</summary>
    public bool RequireProgress(CraftState initial)
    {
        if (decisions != 0) throw new InvalidOperationException("Craft already started");
        guard = true;
        failureCount = count = 0;
        if (Simulator.IsFinished(finish, initial)) return false;
        return (Route(initial, saved, out count) ||
            (longer ??= new ProgressBeam(finish)).Find(initial, saved, out count)) && Replay(initial);
    }

    public CraftAction Next(CraftState x, double seconds = double.PositiveInfinity,
        double buffSeconds = 2, double actionSeconds = 3, int stalled = 0)
    {
        if (Simulator.IsFinished(top, x)) return CraftAction.None;
        decisions++;
        bool hard = required > 0;
        // Before bronze, forcing a long synthesis-only route can forfeit the
        // entire reward. Preserve the caller's strategy until the first grade
        // unless the next step can break the craft or exhaust the clock.
        bool early = !guard && baseline != null && !hard && x.Quality < ladder.LowestQuality;
        bool invest = adaptive && !hard && !double.IsFinite(seconds) && x.InnerQuiet >= 6 &&
            x.Quality < top.MinimumQuality && x.Durability > 10 &&
            top.MaxProgress - x.Progress > 10L * top.BaseProgress &&
            top.MaxProgress - x.Progress > top.BaseProgress * (x.CP + 1.5 * x.Durability) / 22 &&
            x.Condition is Condition.Good or Condition.Malleable or Condition.Centered;
        if (early && !invest && !double.IsFinite(seconds) && x.Durability > 20)
            return baseline!.Decide(x);
        var goal = top;
        if (!adaptive && !early && !hard && x.Quality < top.MinimumQuality)
        {
            var est = planner.Best(top, x).Estimate;
            if (Probability(est) < .8f) goal = ladder;
        }
        choices.Clear();
        var best = adaptive && baseline != null && !hard ? baseline.Ranked(x, choices) :
            early ? new Choice(baseline!.Decide(x), default) :
            planner.Search(goal, x, depth, width: hard && baseline == null && x.CP < 100 ? 9 : 6, seen: choices);
        var action = InitialChoice = best.Action;
        if (x.Quality < required)
        {
            // Never treat a below-minimum synthesis as a successful rescue.
            // A short horizon gives a lower bound, not the full craft probability.
            // Discounted values also reward speed. For a mandatory gate favor
            // a measurably better chance unless the mission clock is tight.
            float chance = Probability(best.Estimate);
            foreach (var c in choices)
            {
                float candidate = Probability(c.Estimate);
                if (baseline != null || candidate <= chance + .002f || c.Seconds * actionSeconds / 1.25 > seconds) continue;
                chance = candidate;
                action = c.Action;
            }
            if (x.CP <= 60 && x.Durability <= 25 && x.Step > 1)
            {
                ExactSearches++;
                var plan = Endgame.Solve(top, x, 3, action);
                if (plan.Chance >= 1 - 1e-10 || plan.Chance > chance + .025)
                    action = plan.Action;
            }
            if (!guard) return action;
        }

        if (yes.TryGetValue(x.Condition, out var ypath))
        {
            ypath.CopyTo(saved, 0);
            count = ypath.Length;
        }
        if (no.TryGetValue(x.Condition, out var npath))
        {
            npath.CopyTo(failure, 0);
            failureCount = npath.Length;
        }
        yes.Clear();
        no.Clear();
        bool found = Replay(x);
        if (!found && failureCount > 0)
        {
            (saved, failure) = (failure, saved);
            count = failureCount;
            found = Replay(x);
        }
        failureCount = 0;
        if (!found && !Route(x, saved, out count))
        {
            count = 0;
            UnverifiedSteps++;
            return guard ? CraftAction.None : action;
        }
        double Cost(CraftAction a) => ActionInfo.Of(a).Has(ActionTraits.Progress | ActionTraits.Quality)
            ? actionSeconds : buffSeconds;
        double Duration(CraftAction[] route, int n)
        {
            double t = 0;
            for (int i = 0; i < n; i++) t += Cost(route[i]);
            return t;
        }
        bool deadline = guard && decisions >= 220 ||
            double.IsFinite(seconds) && seconds <= Duration(saved, count) + actionSeconds;
        bool waiting = adaptive && stalled >= 4 && !hard && x.Quality < top.MinimumQuality &&
            action is CraftAction.Observe or CraftAction.TricksOfTheTrade or CraftAction.FinalAppraisal;
        if ((price || duel == null) && invest && action is CraftAction.TrainedFinesse or CraftAction.Observe or CraftAction.TricksOfTheTrade or CraftAction.BasicTouch)
        {
            // Convert a favorable orb into progress before reaching the point
            // where an entire grade would have to be spent on synthesis.
            var work = x.Condition == Condition.Good ? CraftAction.IntensiveSynthesis : CraftAction.RapidSynthesis;
            if (Simulator.Check(finish, x, work) == ActionError.None && Prefer(x, action, work, 0))
            {
                if (Challenge(x, work, best.Action))
                {
                    action = best.Action;
                    if (Accept()) { Changes++; return action; }
                }
                action = work;
                if (Accept()) { QualityChanges++; if (credit != null) CreditSwitches++; return action; }
                action = best.Action;
                failureCount = 0;
            }
        }
        if (early && !waiting && !deadline && action != CraftAction.None)
        {
            bool Breaks(bool success)
            {
                var after = Simulator.Apply(finish, x, action, success, Condition.Normal);
                return after.Progress < finish.MaxProgress && after.Durability <= 0;
            }
            if (!Breaks(true) && (Simulator.SuccessRate(x, action) >= 1 || !Breaks(false)))
            {
                count = 0;
                return action;
            }
        }
        bool Safe(bool success, CraftAction[] path, out int n)
        {
            n = 0;
            var y = Simulator.Apply(finish, x, action, success, Condition.Normal);
            if (y.Progress >= finish.MaxProgress) return Cost(action) <= seconds;
            if (y.Durability <= 0) return false;
            if (!Route(y, path, out n))
            {
                if (!adaptive || action != best.Action) return false;
                if (y.CP < 18 || !(longer ??= new ProgressBeam(finish)).Find(y, path, out n))
                {
                    // A condition tree replaces a missed unconditional proof
                    // only on untimed crafts, never across a mission deadline.
                    n = 0;
                    return tree != null && !double.IsFinite(seconds) && tree.Cover(x, action, success, success ? yes : no);
                }
                Recovered++;
            }
            return Cost(action) + Duration(path, n) <= seconds + 1e-6;
        }
        // FinishPlan covers both outcome branches independently. On the next
        // observation replay or find the matching suffix for the realized state.
        bool Accept()
        {
            yes.Clear();
            no.Clear();
            failureCount = 0;
            if (action == CraftAction.None ||
                Simulator.SuccessRate(x, action) < 1 && !Safe(false, failure, out failureCount) ||
                !Safe(true, spare, out int length)) return false;
            (saved, spare) = (spare, saved);
            count = length;
            return true;
        }
        if (!deadline)
        {
            if (inverse != null && guard && !hard && !double.IsFinite(seconds) && x.Quality < top.MinimumQuality)
            {
                var route = follow;
                follow = null;
                if (route == null || route.Need > x.Quality || Simulator.Check(finish, x, route.Move) != ActionError.None)
                    route = inverse.Find(x);
                if (route != null && route.Move != CraftAction.None && Simulator.SuccessRate(x, route.Move) == 1)
                {
                    var prior = action;
                    action = route.Move;
                    if (Accept())
                    {
                        if (action != prior) ReverseJoins++;
                        follow = route.Tail;
                        return action;
                    }
                    action = prior;
                }
            }
            // Exact first: bank the top tier now if both progress and
            // quality can be guaranteed without another condition roll.
            if (grade != null && !hard && guard && !double.IsFinite(seconds) &&
               x.Quality < top.MinimumQuality && top.MinimumQuality - x.Quality <= 18 * finish.BaseQuality &&
               (action == CraftAction.None || Simulator.SuccessRate(x, action) < 1 ||
                Simulator.Apply(finish, x, action, true, Condition.Normal).Quality < top.MinimumQuality))
            {
                var prior = action;
                foreach (ref readonly var info in ActionInfo.All)
                {
                    var a = info.Action;
                    if (!info.Has(ActionTraits.Quality) || a == prior ||
                       Simulator.Check(finish, x, a) != ActionError.None || Simulator.SuccessRate(x, a) < 1 ||
                       Simulator.Apply(finish, x, a, true, Condition.Normal).Quality < top.MinimumQuality) continue;
                    action = a;
                    if (Accept()) { GradeLocks++; return a; }
                }
                action = prior;
            }
            if (tree != null && price && !hard && x.Quality < top.MinimumQuality &&
                x.Step > 1 && x.CP > 60 && choices.Count > 1 && !double.IsFinite(seconds) &&
                action == best.Action && x.GreatStrides == 0 && x.Condition != Condition.GoodOmen)
            {
                var prices = MarginalPrice.At(planner, top, x);
                double Score(Choice c) => c.Value +
                    .22 * Math.Clamp(prices.Delta(finish, x, c.Action), -.06, .06);
                double keep = Score(best) + .001;
                foreach (var c in choices.OrderByDescending(Score))
                {
                    if (Score(c) <= keep) break;
                    if (c.Action == best.Action || c.Value < best.Value - .01) continue;
                    if (!Prefer(x, best.Action, c.Action, Score(c) - Score(best)))
                    {
                        if (!selectiveCredit) continue;
                        action = best.Action;
                        if (Accept()) return action;
                    }
                    // Compare the unmodified Advisor against the resource
                    // policy only in the support of the paired simulations.
                    // Commit at most once, then use the teacher continuation.
                    else if (duel != null && guard && AdvisorWins == 0 && Covered(x, c.Action) && Covered(x, best.Action))
                    {
                        Duels++;
                        if (duel.PreferAdvisor(finish, x, c.Action))
                        {
                            action = best.Action;
                            if (Accept()) { AdvisorWins++; return action; }
                        }
                    }
                    if (Challenge(x, c.Action, best.Action))
                    {
                        action = best.Action;
                        if (Accept()) { Changes++; return action; }
                    }
                    action = c.Action;
                    if (Accept()) { Repriced++; if (credit != null) CreditSwitches++; return action; }
                }
                action = best.Action;
            }
            if (waiting)
            {
                // A long Observe/Tricks cycle can recover all CP without
                // repairing the last points of durability. Spend that CP now.
                CraftAction[] moves = [CraftAction.ImmaculateMend,CraftAction.MastersMend,
                    CraftAction.MaterialMiracle,CraftAction.SteadyHand,CraftAction.PreciseTouch,
                    CraftAction.PrudentTouch,CraftAction.BasicTouch,CraftAction.HastyTouch];
                foreach (var a in moves)
                {
                    if (a is CraftAction.ImmaculateMend or CraftAction.MastersMend && x.Durability > 20 ||
                        a == CraftAction.SteadyHand && x.SteadyHand > 0 ||
                        a == CraftAction.HastyTouch && x.Expedience > 0 ||
                        Simulator.Check(finish, x, a) != ActionError.None) continue;
                    action = a;
                    if (Accept()) { StallChanges++; return a; }
                }
                action = best.Action;
            }
            if (adaptive && !hard && x.Quality < top.MinimumQuality &&
                action != CraftAction.None && Simulator.Apply(finish, x, action, true, Condition.Normal).Progress >= finish.MaxProgress)
            {
                double prior = Value(x, action);
                if (inverse != null && x.CP <= 140 && x.Durability <= 35 && guard && !double.IsFinite(seconds))
                {
                    var priorAction = action;
                    var chances = new List<(CraftAction Action, double P)>();
                    foreach (var a in new[]{CraftAction.Observe,CraftAction.TricksOfTheTrade,CraftAction.HastyTouch,
                        CraftAction.DaringTouch,CraftAction.GreatStrides,CraftAction.Innovation,CraftAction.TrainedPerfection})
                    {
                        if (a == priorAction || a == CraftAction.HastyTouch && x.Expedience > 0 ||
                           Simulator.Check(finish, x, a) != ActionError.None) continue;
                        double p = inverse.Opportunity(x, a);
                        if (p > prior + .01) chances.Add((a, p));
                    }
                    foreach (var choice in chances.OrderByDescending(c => c.P))
                    {
                        action = choice.Action;
                        if (Accept()) { ChanceRescues++; return action; }
                    }
                    action = priorAction;
                }
                // Salvage a higher grade instead of cashing out when the
                // original search pruned a safe final touch.
                var candidates = new List<(CraftAction Move, double Score)>();
                foreach (ref readonly var info in ActionInfo.All)
                {
                    var a = info.Action;
                    if (!info.Has(ActionTraits.Quality) || a == best.Action ||
                        a == CraftAction.HastyTouch && x.Expedience > 0 ||
                        Simulator.Check(finish, x, a) != ActionError.None) continue;
                    double score = Value(x, a);
                    if (score > prior + .01) candidates.Add((a, score));
                }
                foreach (var candidate in candidates.OrderByDescending(c => c.Score))
                {
                    action = candidate.Move;
                    if (Accept()) { QualityChanges++; return action; }
                }
                action = best.Action;
            }
            // Recompute the gold-only alternative after each observation.
            if (rolling && !double.IsFinite(seconds) && x.CP <= 260 && x.InnerQuiet >= 5 &&
               x.Quality < top.MinimumQuality && Races < 4 && x.Condition != Condition.Normal)
            {
                var other = planner.Best(top, x).Action;
                if (Challenge(x, action, other))
                {
                    var prior = action;
                    action = other;
                    if (Accept()) { Changes++; return action; }
                    action = prior;
                }
            }
            if (Accept()) return action;
            if (adaptive && (!hard || guard && x.Quality < required))
            {
                // The top six can all share the same unaffordable resource
                // requirement. Include safe repairs and preparatory buffs.
                var pool = new List<(CraftAction Move, double Score)>();
                foreach (ref readonly var info in ActionInfo.All)
                {
                    var a = info.Action;
                    if (a == best.Action || a is CraftAction.None or CraftAction.FinalAppraisal ||
                        a == CraftAction.HastyTouch && x.Expedience > 0 ||
                        Simulator.Check(finish, x, a) != ActionError.None) continue;
                    var score = Value(x, a);
                    if (grade != null && guard && x.Quality < top.MinimumQuality && !double.IsFinite(seconds))
                    {
                        // Only compare alternatives after the original
                        // suggestion failed its progress certificate.
                        score = .72 * score + .28 * GradeValue(x, a);
                        if (inverse != null && x.CP <= 140 && x.Durability <= 35 &&
                           top.MaxProgress - x.Progress <= 8 * top.BaseProgress)
                            score = Math.Max(score, inverse.Opportunity(x, a));
                        GradeDecisions++;
                    }
                    pool.Add((a, score));
                }
                foreach (var candidate in pool.OrderByDescending(c => c.Score))
                {
                    if (candidate.Score <= 0) break;
                    action = candidate.Move;
                    if (Accept()) { Rescues++; return action; }
                }
            }
            // A rejected gamble need not force immediate synthesis. Keep
            // trying quality actions only if both outcomes have a witness.
            foreach (var c in choices.OrderByDescending(c => c.Value))
            {
                if (c.Action == best.Action || c.Value <= 0) continue;
                action = c.Action;
                if (Accept()) { Rescues++; return action; }
            }
        }
        failureCount = 0;
        yes.Clear();
        no.Clear();
        var next = saved[0];
        if (next != best.Action) { Rescues++; if (deadline) DeadlineClosures++; }
        Array.Copy(saved, 1, saved, 0, --count);
        return next;
    }

    private float Probability(Estimate e) =>
        Math.Clamp(e.Value / MathF.Pow(planner.Net.TimeFactor, e.Seconds / ValueNet.TimeStep), 0, 1);
}
