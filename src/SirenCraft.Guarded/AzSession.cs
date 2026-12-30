using SirenCraft.Core;
using System.Diagnostics;
using System.Collections.Concurrent;

namespace SirenCraft.Solver;

// Per craft, at most one worker. Never pass the mutable planner, proof
// caches, session or observed RNG to a speculative job.
internal sealed class AzCache(CraftSpec spec, AzModel model, int margin, HorizonModel? duration = null)
{
    private sealed class Frame(int ms)
    {
        internal readonly int Budget = ms;
        internal readonly ConcurrentDictionary<CraftState, AzTree.Node> Ready = new();
    }
    private volatile Frame? current;
    private int running;
    internal int Errors;
    internal const int Visits = 96;
    internal static int Bucket(float seconds) => (int)(Math.Clamp(seconds, 0, 600) / 2) * 2000;
    internal AzTree.Node? Lookup(CraftState state, int ms)
    {
        var f = current;
        return f != null && f.Budget == ms && f.Ready.TryGetValue(state, out var node) ? node : null;
    }
    internal void Stop() => current = null;
    internal bool Schedule(CraftState x, CraftAction action, int ms)
    {
        Stop();
        if (ms < 6000 || x.CP > 260 || x.MaterialMiracleMs > 0 || Volatile.Read(ref running) != 0) return false;
        var yes = Simulator.Apply(spec, x, action, true, Condition.Normal);
        var no = Simulator.SuccessRate(x, action) < 1 ? Simulator.Apply(spec, x, action, false, Condition.Normal) : yes;
        if (!AzTree.Eligible(spec, yes, ms) && !AzTree.Eligible(spec, no, ms)) return false;
        if (Interlocked.CompareExchange(ref running, 1, 0) != 0) return false;
        var frame = new Frame(ms);
        current = frame;
        _ = Task.Run(() =>
        {
            try
            {
                if (current != frame) return;
                long until = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 24 / 1000;
                var tree = new AzTree(spec, model, margin);
                var options = duration == null ? null : new CraftOptions(spec, duration, margin, tree);
                var outcomes = new Dictionary<CraftState, double>();
                double p = Simulator.SuccessRate(x, action);
                var odds = Simulator.NextConditionOdds(spec, x, action);
                for (int i = 0; i < odds.Length; i++)
                {
                    if (odds[i] <= 0) continue;
                    for (int b = 0; b < (p < 1 ? 2 : 1); b++)
                    {
                        var y = Simulator.Apply(spec, x, action, b == 0, (Condition)i);
                        if (AzTree.Eligible(spec, y, ms))
                            outcomes[y] = outcomes.GetValueOrDefault(y) + odds[i] * (b == 0 ? p : 1 - p);
                    }
                }
                foreach (var (y, _) in outcomes.OrderByDescending(kv => kv.Value).Take(12))
                {
                    if (current != frame || Stopwatch.GetTimestamp() >= until) return;
                    if (tree.Search(y, ms, Visits, until) is { } root)
                    {
                        options?.Prepare(y, ms, root, until);
                        if (current == frame && Stopwatch.GetTimestamp() < until) frame.Ready[y] = root;
                    }
                }
            }
            catch (Exception) { Interlocked.Increment(ref Errors); }
            finally { Volatile.Write(ref running, 0); }
        });
        return true;
    }
}

public sealed partial class HqSession
{
    private AzTree? az;
    private AzCache? cache;
    private bool usedAz;
    private CraftOptions? durations;
    internal int OptionVetoes { get; private set; }
    public void EnableOptions(AzModel model, HorizonModel time, bool audit = false, int budgetMs = 160)
    {
        EnableAz(model, false, audit, budgetMs);
        if (az == null) return;
        durations = new(spec, time, stepMarginMs, az);
        cache = new(spec, model, stepMarginMs, time);
        proof.Clock = clock = new ProofClock();
        if (frontier != null) frontier.Clock = clock;
        if (resources != null) resources.Clock = clock;
        if (beam != null) beam.Clock = clock;
    }
    private long proofTicks, proofUntil;
    private ProofClock? clock;
    internal int PeakProofWork { get; private set; }
    internal int Interrupted { get; private set; }
    internal int ShortProofQuota { get; set; }
    internal int DeadlineFallbacks { get; private set; }
    private bool OutOfTime => proofUntil != 0 && Stopwatch.GetTimestamp() >= proofUntil;
    private Dictionary<CraftState, CraftAction[]>? routes;
    private void BeginPlanning()
    {
        long ticks = proofTicks;
        if (clock != null)
        {
            (routes ??= new()).Clear();
            // Don't let wall time in the policy or a scheduler pause cancel
            // a cheap certificate. Limit only substantial proof searches.
            bool tight = ticks <= Stopwatch.Frequency / 20 || remaining < 60;
            int minWork = tight ? 4096 : 262144;
            if (tight) ticks = Math.Min(ticks, Stopwatch.Frequency * 40 / 1000);
            else if (turns < 32 && remaining > 200) ticks *= 5;
            int nodes = 0;
            if (fixedProof && ticks > 0)
            {
                // Count proof expansions, not time spent in the ranking network.
                // The wall deadline remains as an independent safety valve.
                nodes = tight ? (turns < 32 ? 98304 : 65536) : (turns < 32 && remaining > 200 ? 1572864 : 524288);
                minWork = tight ? 16384 : 65536;
                // Compare the two minimum work quanta without scheduler
                // jitter deciding the stopping point.
                if (tight && ShortProofQuota is 4096 or 16384) nodes = minWork = ShortProofQuota;
            }
            if (splitSchedule && ticks > 0)
            {
                // Keep the certified incumbent outside both speculative budgets.
                // Ranking may return a prefix. Never compare a partial expectation.
                long now = Stopwatch.GetTimestamp();
                bool relaxed = balancedSchedule && !tight;
                rankDeadline = now + Stopwatch.Frequency * (relaxed ? 145 : tight ? 55 : 92) / 1000;
                hardDeadline = now + Stopwatch.Frequency * (relaxed ? 240 : tight ? 90 : 145) / 1000;
                minWork = Math.Min(minWork, 512);
                nodes = Math.Min(nodes, relaxed ? 1048576 : tight ? 65536 : 262144);
                clock.Reset(hardDeadline, minWork, nodes);
                return;
            }
            clock.Reset(ticks == 0 ? 0 : Stopwatch.GetTimestamp() + ticks, minWork, nodes);
            return;
        }
        if (ticks != 0) proofUntil = Stopwatch.GetTimestamp() + ticks;
    }
    internal sealed record AzLog(int Step, int Ms, bool Hit, int Moves, int Visits, string Before, string After,
        double Q, double Q0, double Lower, double Elapsed);
    internal List<AzLog>? AzLogs;
    internal bool Speculating { get; private set; }
    internal int AzErrors => cache?.Errors ?? 0;
    public void EnableAz(AzModel net, bool background = true, bool audit = false, int planningMs = 0)
    {
        if (turns != 0 || rescueTree != null || paired != null || az != null) throw new InvalidOperationException();
        if (!spec.Expert || frontier == null || spec.MinimumQuality > 0) return;
        if (planningMs is < 0 or > 1000) throw new ArgumentOutOfRangeException(nameof(planningMs));
        proofTicks = Stopwatch.Frequency * planningMs / 1000;
        az = new(spec, net, stepMarginMs);
        if (background) cache = new(spec, net, stepMarginMs);
        if (audit) AzLogs = new();
    }
    public void StopAz() => cache?.Stop();
    private void PrepareAz(CraftState x, CraftAction a)
    {
        if (usedAz) { StopAz(); Speculating = false; return; }
        Speculating = cache?.Schedule(x, a, AzCache.Bucket(remaining)) == true;
    }
    private CraftAction ImproveAz(CraftState x, CraftAction incumbent)
    {
        int ms = AzCache.Bucket(remaining);
        if (usedAz || az == null || incumbent == CraftAction.None || !AzTree.Eligible(spec, x, ms)) return incumbent;
        long start = Stopwatch.GetTimestamp(), until = start + Stopwatch.Frequency * 7 / 1000;
        var node = cache?.Lookup(x, ms);
        bool hit = node != null;
        node ??= az.Search(x, ms, AzCache.Visits, until);
        if (!hit && node != null) durations?.Prepare(x, ms, node, until);
        var best = node?.Best;
        var orig = node?.Edges.Find(e => e.Action == incumbent);
        var chosen = incumbent;
        double lower = -999;
        if (best != null && orig != null && best != orig && best.Visits >= 12 && best.Q > orig.Q + .25 &&
            x.Condition != Condition.GoodOmen && Stopwatch.GetTimestamp() < until)
        {
            lower = az.Compare(x, ms, incumbent, best.Action, until);
            // Short rollouts regularly miss the value of keeping a full
            // Inner Quiet stack. Require a deterministic improvement now.
            var next = Simulator.Apply(spec, x, best.Action, true, Condition.Normal);
            double bank = az.HQ(next);
            bool closing = x.InnerQuiet <= 2 && x.CP <= 56 && x.Durability <= 15;
            if (lower > .25 && Stopwatch.GetTimestamp() < until && Simulator.SuccessRate(x, best.Action) >= 1 &&
                bank > az.HQ(x) && (closing || best.Action == CraftAction.ByregotsBlessing && bank >= node!.Value) &&
                az.Conservative(x, ms, best.Action) > az.Conservative(x, ms, incumbent) + .25 &&
                Stopwatch.GetTimestamp() < until && Allowed(x, best.Action) && Stopwatch.GetTimestamp() < until)
            {
                if (durations != null && best.Action == CraftAction.ByregotsBlessing &&
                    (HoldBlessing(x, incumbent, ms, until, node!) || Stopwatch.GetTimestamp() >= until))
                    OptionVetoes++;
                else
                {
                    chosen = best.Action;
                    usedAz = true;
                }
            }
        }
        AzLogs?.Add(new(turns, ms, hit, node?.Edges.Count ?? 0, node?.Visits ?? 0, incumbent.ToString(),
            chosen.ToString(), best?.Q ?? 0, orig?.Q ?? 0, double.IsFinite(lower) ? lower : -1000,
            Stopwatch.GetElapsedTime(start).TotalMilliseconds));
        return chosen;
    }
}
