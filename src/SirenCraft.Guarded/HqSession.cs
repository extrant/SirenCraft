using SirenCraft.Core;
namespace SirenCraft.Solver;

/// <summary>Experimental HQ search policies. None of these options issues game actions.</summary>
public enum HqSearchMode
{
    Legacy,             // short DFS witness only
    Frontier,           // also check the exact five-action Normal frontier
    Extended,           // also search longer Pareto-pruned routes
    Timed,              // also spend surplus CP and reserve nominal single-craft mission time
    Corrected,          // use actual final progress for terminal lookahead
    Quality,            // projected quality frontier only
    TreeOnly,           // constrained MCTS without quality frontier
    Tree,               // constrained MCTS plus quality frontier
    Horizon,            // add long-run resource planning
    Guided,             // seek efficient progress while the finish budget is tight
    Policy,             // also allow a learned, masked option policy
    Midgame,            // reprice CP and durability against verified completion routes
    Exchange            // include both branches when pricing progress actions
}

/// <summary>One session per HQ craft. Call Next once per actual step, including free actions.
/// None means finished or no verified fallback. Does not issue game actions.</summary>
public sealed partial class HqSession
{
    private readonly Planner planner;
    private readonly SurvivalNet? reserve;
    private readonly CraftSpec spec, top, ladder;
    private readonly FinishPlan proof = new();
    private readonly FinishFrontier? frontier;
    private readonly ProgressBeam? beam;
    private readonly ResourcePlan? resources;
    private SafetyTree? rescueTree;
    public int ShadowChanges { get; private set; }
    public int ShadowJoins => rescueTree?.Joins ?? 0;
    public void EnableShadow()
    {
        if (turns != 0 || paired != null) throw new InvalidOperationException("Craft already started");
        if (spec.Expert && frontier != null) rescueTree = new SafetyTree(spec, frontier);
    }

    private CraftAction ShadowChoice(CraftState x, CraftSpec goal, CraftAction incumbent)
    {
        if (rescueTree == null || x.Step <= 1 || x.Quality >= spec.MaxQuality ||
            x.CP < 55 || options.Count < 2 || x.GreatStrides > 0 || x.Innovation > 0 || x.Condition == Condition.GoodOmen ||
            incumbent == CraftAction.None || remaining < 18) return incumbent;
        int index = options.FindIndex(c => c.Action == incumbent);
        if (index < 0 || remaining < options[index].Seconds * 1.5 + 35 || x.InnerQuiet < 6) return incumbent;
        var prices = MarginalPrice.At(planner, goal, x);
        double Score(Choice c)
        {
            var value = Math.Min(1, c.Value / Math.Pow(planner.Net.TimeFactor, c.Seconds / ValueNet.TimeStep));
            return value + .10 * Math.Clamp(prices.Delta(spec, x, c.Action), -.05, .05);
        }
        double best = Score(options[index]) + .003;
        var pick = incumbent;
        foreach (var c in options)
        {
            if (c.Action == incumbent || c.Value < options[index].Value - .005 || c.Seconds * 1.5 + 35 > remaining) continue;
            double v = Score(c);
            if (v > best && Allowed(x, c.Action)) (pick, best) = (c.Action, v);
        }
        if (pick != incumbent) ShadowChanges++;
        return pick;
    }
    public int Learned { get; private set; }
    public int Extended { get; private set; }
    private int extra;
    private readonly SetupPolicy? setup;
    private int setupDepth = SetupPolicy.Horizon;
    private readonly bool spend;
    private readonly HqSearchMode searchMode;
    private readonly QualityFrontier? qualityPlans;
    public int Corrections { get; private set; }
    private float remaining = float.PositiveInfinity;
    public int Recovered { get; private set; }
    private int rescues;
    private readonly List<Choice> options = new();
    private readonly float risk;
    private readonly bool selective;
    private const int Limit = 210;
    private readonly CraftAction[] previous = new CraftAction[48], failed = new CraftAction[48];
    private int yesCount, noCount, turns;
    public int Blocked { get; private set; }
    public int Changed { get; private set; }
    public int Forced { get; private set; }

    public HqSession(Recipe r, CraftSpec s, Planner quality, SurvivalNet? survival, float weight, float finishWorth, bool selective = true,
        HqSearchMode mode = HqSearchMode.Legacy, SetupPolicy? policy = null)
    {
        if (!float.IsFinite(weight) || weight < 0 || weight > 1 || weight > 0 && survival == null)
            throw new ArgumentOutOfRangeException(nameof(weight));
        if (!float.IsFinite(finishWorth) || finishWorth < 0 || finishWorth > 1)
            throw new ArgumentOutOfRangeException(nameof(finishWorth));
        if (!r.CanHq || r.Collectable || r.RequiredQuality != 0 || s.MinimumQuality != 0 || s.Ladder != null || s.Level != 100)
            throw new ArgumentException("Requires a level 100 crafter and an HQ recipe without a minimum quality.");
        this.selective = selective;
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        beam = mode >= HqSearchMode.Extended ? new ProgressBeam(s) : null;
        if (mode >= HqSearchMode.Horizon) resources = new ResourcePlan(s);
        if (mode >= HqSearchMode.Policy) setup = policy ?? throw new ArgumentNullException(nameof(policy));
        searchMode = mode;
        spend = mode >= HqSearchMode.Timed;
        if (spend && r.MissionSeconds > 0) remaining = r.MissionSeconds - 1;
        frontier = mode >= HqSearchMode.Frontier ? new FinishFrontier(s) : null;
        if (mode == HqSearchMode.Quality || mode >= HqSearchMode.Tree)
            qualityPlans = new QualityFrontier(s, frontier!);
        spec = s; planner = quality; reserve = survival; risk = weight;
        top = s.With(goal: s.MaxQuality);
        var tiers = new List<(CraftSpec Goal, float Gain)> { (s, finishWorth) };
        float last = finishWorth;
        foreach (int pct in new[] { 45, 60, 70, 75, 80, 85, 90, 95, 100 })
        {
            int q = (int)Math.Ceiling(s.MaxQuality * pct / 100.0);
            float value = finishWorth + (1 - finishWorth) * CraftFactory.HqPercent(q, s.MaxQuality) / 100f;
            tiers.Add((s.With(goal: q), value - last));
            last = value;
        }
        ladder = s.With(goal: s.MaxQuality, ladder: tiers.ToArray());
    }

    private bool Witness(in CraftState state, CraftAction a, bool success, Span<CraftAction> route, out int length)
    {
        if (adaptiveWork && safe != null && safe.State == state && a == safe.Action && a != CraftAction.None)
        {
            var tail = success ? safe.Yes.AsSpan(0, safe.Success) : safe.No.AsSpan(0, safe.Failure);
            if (tail.Length <= route.Length && CheckTail(state, a, success, tail))
            {
                tail.CopyTo(route); length = tail.Length; ReusedTails++;
                return true;
            }
        }
        var next = Simulator.Apply(spec, state, a, success, Condition.Normal);
        float spent = ActionInfo.Of(a).Seconds;
        if (Route(next, route, out length) && Fits(route[..length], spent)) return true;
        if (rescueTree != null && next.Durability > 0 && next.Progress < spec.MaxProgress)
        {
            // A stored HQ suffix is a single sequence. Join on a favorable
            // condition only when its transition is certain and untimed by Miracle.
            var odds = Simulator.NextConditionOdds(spec, state, a);
            for (int i = 0; i < odds.Length; i++)
            {
                if (odds[i] != 1 || state.MaterialMiracleMs > 0) continue;
                var branch = next with { Condition = (Condition)i };
                if (rescueTree.Join(branch, route, out length) && Fits(route[..length], spent)) return true;
            }
        }
        // Use a known Good only when the transition is certain. The very next step
        // consumes it; the rest of the witness never assumes another favourable roll.
        if (resources == null || route.IsEmpty || next.Durability <= 0 || state.MaterialMiracleMs > 0 ||
            Simulator.NextConditionOdds(spec, state, a)[(int)Condition.Good] < 1) return false;
        next.Condition = Condition.Good;
        foreach (var proc in GuaranteedGood)
        {
            if (Simulator.Check(spec, next, proc) != ActionError.None) continue;
            var after = Simulator.Apply(spec, next, proc, true, Condition.Normal);
            if (!Route(after, route[1..], out int tail)) continue;
            route[0] = proc;
            length = tail + 1;
            if (Fits(route[..length], spent)) { extra++; return true; }
        }
        return false;
    }
    private static readonly CraftAction[] GuaranteedGood = [CraftAction.IntensiveSynthesis, CraftAction.TricksOfTheTrade];

    private bool Fits(ReadOnlySpan<CraftAction> path, float spent = 0)
    {
        if (float.IsPositiveInfinity(remaining)) return true;
        bool actionIncluded = spent > 0;
        foreach (var a in path) spent += ActionInfo.Of(a).Seconds;
        return spent + (path.Length + (actionIncluded ? 1 : 0)) * stepMarginMs * .001 <= remaining;
    }

    /// <summary>Copy a verified normal-condition progress route without consuming a turn.
    /// Use on a separate session for preflight. Failure is not an impossibility proof.</summary>
    public bool TryFinish(CraftState st, Span<CraftAction> path, out int length)
    {
        length = 0;
        if (path.Length < 48) throw new ArgumentException("Requires a 48-action buffer.");
        if (contingency != null && st == Simulator.Initial(spec))
        {
            length = contingency.CopyOpening(path);
            return true;
        }
        if (!Route(st, path[..48], out var n) || !Fits(path[..n]) || !Replay(st, path[..n])) return false;
        length = n;
        return true;
    }

    private bool Route(in CraftState st, Span<CraftAction> route, out int length)
    {
        if (OutOfTime) { length = 0; return false; }
        if (clock is { Until: > 0 } && routes != null)
        {
            if (routes.TryGetValue(st, out var copy) && copy.Length <= route.Length && Replay(st, copy))
            {
                copy.CopyTo(route); length = copy.Length; return true;
            }
            if (!FindRoute(st, route, out length)) return false;
            if (length > 0 && routes.Count < 96) routes[st] = route[..length].ToArray();
            return true;
        }
        return FindRoute(st, route, out length);
    }

    private bool FindRoute(in CraftState st, Span<CraftAction> route, out int length)
    {
        if (proof.Find(spec, st, route, out length)) return true;
        if (frontier == null || st.Durability <= 0) return false;
        if (searchMode >= HqSearchMode.Midgame && spec.MaxProgress - st.Progress >= 6 * spec.BaseProgress &&
            ReserveTable.Get(spec) is { } t && t.Route(spec, st, route, out length))
        {
            TableUses++;
            return true;
        }
        if (!frontier.Find(st, route, out length) &&
           (beam == null || !beam.Find(st, route[..Math.Min(28, route.Length)], out length)))
        {
            if (OutOfTime || resources == null || !resources.Find(st, route, out length)) return false;
            extra++;
        }
        rescues++;
        return true;
    }

    /// <summary>Diagnostic check at the current step, before calling Next. Does not consume a turn.</summary>
    public bool HasFallback(in CraftState state, CraftAction action) => Allowed(state, action);

    public int Searches { get; private set; }
    public int Switched { get; private set; }
    public int Simulations { get; private set; }

    private bool Allowed(in CraftState state, CraftAction a)
    {
        if (a == CraftAction.None || Simulator.Check(spec, state, a) != ActionError.None ||
            a == CraftAction.HastyTouch && state.Expedience > 0) return false;
        Span<CraftAction> buffer = stackalloc CraftAction[48];
        if (safe != null && safe.State == state)
        {
            Span<CraftAction> other = stackalloc CraftAction[48];
            int nn = 0;
            if (!Witness(state, a, true, buffer, out int ny) ||
               Simulator.SuccessRate(state, a) < 1 && !Witness(state, a, false, other, out nn)) return false;
            Remember(state, a, buffer[..ny], other[..nn]);
            return true;
        }
        return Witness(state, a, true, buffer, out _) && (Simulator.SuccessRate(state, a) == 1 ||
            Witness(state, a, false, buffer, out _));
    }

    // Recheck the prior witness on the observed state before executing its first step.
    private bool Replay(CraftState st, ReadOnlySpan<CraftAction> path)
    {
        foreach (var a in path)
        {
            if (Simulator.Check(spec, st, a) != ActionError.None || Simulator.SuccessRate(st, a) != 1) return false;
            st = Simulator.Apply(spec, st, a, true, Condition.Normal);
            if (st.Progress >= spec.MaxProgress) return true;
        }
        return false;
    }

    private float Slack(in CraftState state, CraftAction a)
    {
        if (reserve == null || state.Quality >= spec.MaxQuality) return 0;
        var p = (float)Simulator.SuccessRate(state, a);
        var good = Simulator.Apply(spec, state, a, true, Condition.Normal);
        if (good.Progress >= spec.MaxProgress) return 0;
        float value = p * reserve.Predict(spec, good);
        if (p < 1) value += (1 - p) * reserve.Predict(spec, Simulator.Apply(spec, state, a, false, Condition.Normal));
        return value;
    }

    private double Reward(int quality) => CraftFactory.HqPercent(quality, spec.MaxQuality) + 0.01 * quality / spec.MaxQuality;

    // After the next condition is visible, the best single safe touch can be chosen separately.
    private double OneMore(CraftState st)
    {
        double baseline = Reward(st.Quality), best = baseline;
        if (Simulator.IsFinished(spec, st) || st.Quality >= spec.MaxQuality) return baseline;
        foreach (ref readonly var info in ActionInfo.All)
        {
            if (!info.Has(ActionTraits.Quality)) continue;
            var a = info.Action;
            int q = Math.Min(spec.MaxQuality, st.Quality + Simulator.QualityGain(spec, st, a));
            double score = baseline + Simulator.SuccessRate(st, a) * (Reward(q) - baseline);
            if (score > best && Allowed(st, a)) best = score;
        }
        return best;
    }

    private CraftAction LastTouches(CraftState st, CraftAction current)
    {
        double best = Reward(st.Quality);
        var chosen = current;
        foreach (ref readonly var info in ActionInfo.All)
        {
            var a = info.Action;
            if (!info.Has(ActionTraits.Quality) && a is not (CraftAction.GreatStrides or CraftAction.Innovation
                or CraftAction.TrainedPerfection or CraftAction.QuickInnovation or CraftAction.HeartAndSoul
                or CraftAction.TricksOfTheTrade or CraftAction.CarefulObservation or CraftAction.Observe)) continue;
            if (!Allowed(st, a)) continue;
            var odds = Simulator.NextConditionOdds(spec, st, a);
            double p = Simulator.SuccessRate(st, a), value = 0;
            for (int i = 0; i < odds.Length; i++)
            {
                if (odds[i] <= 0) continue;
                value += odds[i] * p * OneMore(Simulator.Apply(spec, st, a, true, (Condition)i));
                if (p < 1) value += odds[i] * (1 - p) * OneMore(Simulator.Apply(spec, st, a, false, (Condition)i));
            }
            if (value > best + 1e-8) { best = value; chosen = a; }
        }
        // No safe quality gain within two actions. Only delay an otherwise certain
        // zero-quality finish when a condition change can still unlock another touch.
        if (spend && chosen != CraftAction.None && Simulator.SuccessRate(st, chosen) == 1 &&
            Simulator.QualityGain(spec, st, chosen) == 0 && st.FinalAppraisal == 0 &&
            st.Progress + Simulator.ProgressGain(spec, st, chosen) >= spec.MaxProgress)
        {
            if (st.CP < spec.MaxCP && Allowed(st, CraftAction.TricksOfTheTrade)) return CraftAction.TricksOfTheTrade;
            if (Allowed(st, CraftAction.CarefulObservation)) return CraftAction.CarefulObservation;
            if (Allowed(st, CraftAction.Observe)) return CraftAction.Observe;
        }
        return chosen;
    }

    // In long ordinary crafts, a proc spent on synthesis under Muscle Memory or
    // Veneration can replace several later actions. Only commit under resource pressure.
    private CraftAction Invest(CraftState st, CraftAction current)
    {
        int left = spec.MaxProgress - st.Progress;
        if (spec.Expert || left < 10 * spec.BaseProgress || st.SteadyHand > 0) return current;
        double work = (double)left / spec.BaseProgress;
        double budget = st.CP + 1.5 * (st.Durability + st.Manipulation * 5 +
                (st.TrainedPerfectionReady || st.TrainedPerfectionActive ? 20 : 0));
        if (work < .077 * budget) return current;
        if ((st.Veneration > 0 || st.MuscleMemory > 0) && st.Condition is Condition.Good or Condition.Excellent &&
            Allowed(st, CraftAction.IntensiveSynthesis)) return CraftAction.IntensiveSynthesis;
        if (st.Veneration > 0 && current is CraftAction.Observe or CraftAction.CarefulSynthesis
            or CraftAction.BasicSynthesis or CraftAction.Groundwork && Allowed(st, CraftAction.RapidSynthesis))
            return CraftAction.RapidSynthesis;
        if (st.TrainedPerfectionReady && st.Veneration == 0 && st.MuscleMemory <= 1 &&
            current == CraftAction.Observe && Allowed(st, CraftAction.TrainedPerfection))
            return CraftAction.TrainedPerfection;
        return current;
    }

    public CraftAction Next(in CraftState state)
    {
        proofUntil = 0;
        if (Simulator.IsFinished(spec, state)) return CraftAction.None;
        if (contingency != null) return contingency.Next(state);
        Span<CraftAction> saved = stackalloc CraftAction[48];
        int count;
        if (Replay(state, previous.AsSpan(0, yesCount))) { count = yesCount; previous.CopyTo(saved); }
        else if (Replay(state, failed.AsSpan(0, noCount))) { count = noCount; failed.CopyTo(saved); }
        else if (!Route(state, saved, out count)) return CraftAction.None;
        if (!Fits(saved[..count]) && !VerifiedTimeFits(saved[..count]))
        {
            if (!fixedProof || !CanCommitLast(state, saved[..count])) return CraftAction.None;
            turns++;
            Charge(saved[0]);
            StopAz();
            return saved[0];
        }
        // Only speculative work can expire. Never time out acquisition or
        // replay of the already certified suffix.
        BeginPlanning();
        if (safe != null) { safe.Action = CraftAction.None; safe.State = default; safe.Score = float.NegativeInfinity; }
        try { return PlanTurn(state, saved, count); }
        catch (ProofExpired)
        {
            // The mutable witness buffers may be partly written. Use only
            // the verified copy made before entering speculative search.
            Interrupted++;
            return ResumeVerified(state, saved, count);
        }
        finally
        {
            proofUntil = 0;
            if (clock != null) { PeakProofWork = Math.Max(PeakProofWork, clock.Work); clock.Until = 0; }
        }
    }

    private CraftAction ResumeVerified(CraftState state, ReadOnlySpan<CraftAction> saved, int count)
    {
        if (OutOfTime || clock?.Expired == true)
        {
            DeadlineFallbacks++;
            var move = OnCut(state);
            if (move != CraftAction.None)
            {
                Charge(move);
                if (cache != null) PrepareAz(state, move);
                return move;
            }
        }
        Forced++;
        saved.Slice(1, count - 1).CopyTo(previous);
        yesCount = count - 1;
        noCount = 0;
        Charge(saved[0]);
        if (cache != null) PrepareAz(state, saved[0]);
        return saved[0];
    }

    private CraftAction PlanTurn(in CraftState state, Span<CraftAction> saved, int count)
    {
        turns++;
        CraftAction chosen = turns <= Limit ? FastPath(state) : CraftAction.None;
        if (turns <= Limit && chosen == CraftAction.None)
        {
            var goal = top;
            if (state.Quality < spec.MaxQuality)
            {
                var e = planner.Best(top, state).Estimate;
                if (e.Value / MathF.Pow(planner.Net.TimeFactor, e.Seconds / ValueNet.TimeStep) < 0.8f) goal = Target(state);
            }
            options.Clear();
            var search = TimedSearch(state);
            var best = search.SearchUntil(goal, state, 2, rankDeadline, seen: options);
            if (rankDeadline != 0 && System.Diagnostics.Stopwatch.GetTimestamp() >= rankDeadline) RankCuts++;
            if (options.Count == 0) options.Add(best);
            if (safe != null) Seed(state, saved[..count], search.TimePrice);
            AllocateProof(state, best.Action);
            if (hardDeadline != 0 && clock != null)
            {
                // Proof has its own slice, capped by an end-to-end deadline.
                CheckPhase();
                long slice = System.Diagnostics.Stopwatch.Frequency * (proofTicks <= System.Diagnostics.Stopwatch.Frequency / 20 ? 30 : balancedSchedule ? 165 : 65) / 1000;
                clock.Until = Math.Min(hardDeadline, System.Diagnostics.Stopwatch.GetTimestamp() + slice);
            }
            bool ok = Allowed(state, best.Action);
            if (!ok) Blocked++;
            float score = float.NegativeInfinity;
            if (selective && ok) chosen = best.Action;
            else
            {
                foreach (var c in options)
                {
                    float q = c.Value - search.TimePrice * c.Seconds;
                    if (q + risk < score || (c.Action == best.Action ? !ok : !Allowed(state, c.Action))) continue;
                    float v = q + risk * Slack(state, c.Action);
                    if (v > score) { score = v; chosen = c.Action; }
                }
            }
            CheckPhase();
            chosen = Reprice(state, chosen, search);
            if (convert && ok) chosen = PriceSlack(state, chosen, search);
            if (rescueTree != null && ok) chosen = ShadowChoice(state, goal, chosen);
            // If the network would stop short of HQ, spend genuinely spare resources on a touch.
            bool ending = chosen == CraftAction.None ||
                Simulator.ProgressGain(spec, state, chosen) >= spec.MaxProgress - state.Progress;
            if (searchMode >= HqSearchMode.Corrected && ending && chosen != CraftAction.None &&
                Simulator.Apply(spec, state, chosen, true, Condition.Normal).Progress < spec.MaxProgress)
            {
                ending = false;
                Corrections++;
            }
            if (ending && state.Quality < spec.MaxQuality && !OutOfTime)
            {
                if (selective) chosen = LastTouches(state, chosen);
                else
                {
                    double gain = chosen == CraftAction.None ? 0 : Simulator.QualityGain(spec, state, chosen);
                    foreach (ref readonly var info in ActionInfo.All)
                    {
                        var action = info.Action;
                        if (!info.Has(ActionTraits.Quality)) continue;
                        double add = Simulator.SuccessRate(state, action) * Math.Min(spec.MaxQuality - state.Quality, Simulator.QualityGain(spec, state, action));
                        if (add > gain && Allowed(state, action)) { chosen = action; gain = add; }
                    }
                }
            }
            if (searchMode >= HqSearchMode.Quality && state.Quality < spec.MaxQuality && !OutOfTime)
            {
                var revised = Refine(state, chosen, !ok, ending);
                if (revised != chosen && Allowed(state, revised)) { chosen = revised; Switched++; }
            }
            if (searchMode >= HqSearchMode.Guided && state.Quality < spec.MaxQuality)
                chosen = Invest(state, chosen);
            if (setup != null && setupDepth > 0 && state.Durability <= 20 && state.Manipulation == 0 &&
                state.WasteNot == 0 && !state.TrainedPerfectionActive && !state.TrainedPerfectionReady &&
                chosen is CraftAction.ByregotsBlessing or CraftAction.Observe)
            {
                var proposed = setup.Suggest(spec, state, setupDepth, out float benefit);
                if (proposed != CraftAction.None && proposed != chosen &&
                   (benefit > .025f || proposed == CraftAction.ByregotsBlessing && state.GreatStrides == 1) &&
                   Allowed(state, proposed))
                {
                    Learned++;
                    chosen = proposed;
                }
                if (proposed != CraftAction.None) setupDepth--;
            }
            if (searchMode >= HqSearchMode.Midgame && state.Quality < spec.MaxQuality)
                chosen = Balance(state, chosen);
            if (deadline) chosen = SpendBeforeTimeout(state, chosen);
            if (closeOut) chosen = CloseOut(state, chosen);
            if (stopping != null) chosen = StopOrContinue(state, chosen);
            if (convert) chosen = ConvertQuality(state, chosen);
            if (paired != null) chosen = CompareFinish(state, chosen);
            CheckPhase();
            if (az != null && !OutOfTime) chosen = ImproveAz(state, chosen);
            if (ok && chosen != best.Action) Changed++;
        }
        // The bounded search can return a different witness as its cache fills.
        // Keep the independent copy of the old route until both new proofs fit.
        noCount = 0;
        rescues = extra = 0;
        if (OutOfTime || chosen == CraftAction.None || !Witness(state, chosen, true, previous, out yesCount) ||
           Simulator.SuccessRate(state, chosen) < 1 && !Witness(state, chosen, false, failed, out noCount))
        {
            return ResumeVerified(state, saved, count);
        }
        Charge(chosen);
        if (cache != null) PrepareAz(state, chosen);
        if (rescues > 0) Recovered++;
        if (extra > 0) Extended++;
        return chosen;
    }
}
