using SirenCraft.Core;

namespace SirenCraft.Solver;

/// <summary>One craft in a timed, repeatable mission. Reservations can fall but never rise.
/// The caller supplies the real remaining stock, including rewards already received.</summary>
public sealed class RollingBudget(Planner planner, CraftSpec goal, MissionBudget initial,
    double expectedSeconds, int stageGap, int maximumScore)
{
    public MissionBudget Current { get; private set; } = initial;
    private readonly int initialReserve = initial.Reserved;
    public int Released => initialReserve - Current.Reserved;
    private int checks, stalled, progress, quality;
    public int Stalled => stalled;

    public CraftState Update(CraftState raw, int left, double seconds)
    {
        if (raw.Progress > progress || raw.Quality > quality) stalled = 0;
        else if (checks > 0) stalled++;
        progress = raw.Progress;
        quality = raw.Quality;
        checks++;
        var own = Current.Limit(raw, left);
        if (Current.Reserved == 0 || left <= 0 || raw.Quality >= goal.MinimumQuality ||
            raw.MaterialMiracleMs > 0 || raw.SteadyHand > 0 || checks == 1) return own;
        // Reassess when a charge is about to become useful, including the
        // first step after a buff runs out. Never count a future refund here.
        if (checks % 4 != 2 && stalled < 4 && left > Current.Reserved) return own;
        int reserve = Math.Min(Current.Reserved, left);
        var now = planner.Best(goal, own).Estimate;
        double needed = Math.Max(0, now.Seconds * 1.5);
        double usefulTime = Math.Max(0, seconds - needed);
        int later = (int)Math.Clamp(Math.Floor(usefulTime / Math.Max(1, expectedSeconds)), 0, Current.Crafts - 1);
        if (later == 0 || stalled >= 5) reserve = 0;
        else
        {
            // Only reserve for attempts still likely to fit. A threshold
            // requiring perfect items has no slack for a low-scoring first item.
            reserve = Math.Min(reserve, (int)Math.Ceiling(Current.Available * later / (double)Current.Crafts));
            bool perfect = stageGap > 0 && maximumScore > 0 && stageGap >= Current.Crafts * maximumScore;
            if (perfect) reserve = Math.Min(reserve, left / 2);
            float Chance(Estimate e) => Math.Clamp(e.Value /
                MathF.Pow(planner.Net.TimeFactor, e.Seconds / ValueNet.TimeStep), 0, 1);
            double best = Chance(now);
            int allow = Current.Reserved;
            for (int k = reserve - 1; k >= 0; k--)
            {
                var expanded = (Current with { Reserved = k }).Limit(raw, left);
                double value = Chance(planner.Best(goal, expanded).Estimate);
                // Fewer charges in the next craft have an opportunity cost.
                if (value - best > (allow - k) * (perfect ? .02 : .08))
                    (best, allow) = (value, k);
            }
            reserve = Math.Min(reserve, allow);
        }
        Current = Current with { Reserved = reserve };
        return Current.Limit(raw, left);
    }
}
