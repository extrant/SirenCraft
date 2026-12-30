using SirenCraft.Core;

namespace SirenCraft.Solver;

/// <summary>Allocate only charges already credited by the game. Replan at each craft,
/// including after a failure, refund or stage transition. No future state is sampled.</summary>
public readonly record struct MissionBudget(int Available, int Reserved, int Crafts)
{
    public int Allowance => Available - Reserved;

    public CraftState Limit(CraftState state, int remaining)
    {
        int own = Math.Clamp(remaining - Reserved, 0, Allowance);
        return state with
        {
            MaterialMiracleLeft = (byte)Math.Min(own, (int)state.MaterialMiracleLeft),
            SteadyHandLeft = (byte)Math.Min(own, (int)state.SteadyHandLeft)
        };
    }

    // Number of attempts before the next replanning boundary. Credit a
    // replenishment only when the next actual mission snapshot confirms it.
    public static int Horizon(int supply, double seconds, double duration,
        int scoreGap, int multiplier, bool replenishes)
    {
        int n = Math.Clamp(supply, 1, 64);
        if (double.IsFinite(seconds) && duration > 0)
            n = (int)Math.Clamp(Math.Floor(seconds / duration), 1, n);
        if (scoreGap > 0 && replenishes)
            n = (int)Math.Clamp(Math.Ceiling(scoreGap / (10.0 * Math.Max(1, multiplier))), 1, n);
        return n;
    }

    // Each row gives expected utility with 0..available charges for one craft.
    // A chain needs every link, while a repeatable mission adds scores.
    public static MissionBudget Allocate(int available, IReadOnlyList<double[]> rows, bool chain)
    {
        if (available < 0 || rows.Count == 0 || rows.Any(r => r.Length != available + 1))
            throw new ArgumentException("Expected one value per possible charge count");
        if (rows.Count == 1 || available == 0) return new(available, 0, rows.Count);
        double U(double v) => chain ? Math.Log(Math.Max(.001, v)) : v;
        var rest = new double[available + 1];
        for (int i = rows.Count - 1; i >= 1; i--)
        {
            var next = new double[available + 1];
            for (int n = 0; n <= available; n++)
            {
                next[n] = double.NegativeInfinity;
                for (int k = 0; k <= n; k++)
                    next[n] = Math.Max(next[n], U(rows[i][k]) + rest[n - k]);
            }
            rest = next;
        }
        var values = Enumerable.Range(0, available + 1).Select(k => U(rows[0][k]) + rest[available - k]).ToArray();
        var fair = (available + rows.Count - 1) / rows.Count;
        double cutoff = values.Max() - .003;
        var use = Enumerable.Range(0, available + 1).Where(k => values[k] >= cutoff).MinBy(k => Math.Abs(k - fair));
        return new(available, available - use, rows.Count);
    }
}
