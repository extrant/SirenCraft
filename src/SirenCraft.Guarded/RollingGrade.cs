using SirenCraft.Core;
using System.Diagnostics;

namespace SirenCraft.Solver;

public sealed partial class ThresholdSession
{
    private bool rolling;
    public int Races { get; private set; }
    public int Changes { get; private set; }
    public int Skipped { get; private set; }
    public int Uncertain { get; private set; }
    public void EnableRolling()
    {
        if (decisions != 0 || duel == null || required != 0) throw new InvalidOperationException();
        rolling = true;
    }

    // Surrogates only rank two already covered moves. No rollout is a
    // certificate. The foreground must recheck the selected move in Accept.
    private bool Challenge(CraftState root, CraftAction incumbent, CraftAction alternative)
    {
        if (!rolling || !guard || incumbent == alternative || Races >= 4 || root.CP > 260 ||
           root.InnerQuiet < 5 || root.Quality >= top.MinimumQuality ||
           !Covered(root, incumbent) || !Covered(root, alternative)) return false;
        Races++;
        const int samples = 5;
        long until = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 15 / 1000;
        // Separate RNG per pair. No knowledge of the actual simulation seed.
        int Run(CraftAction first)
        {
            int mask = 0;
            for (int i = 0; i < samples; i++)
            {
                var rng = new Rng((ulong)(103123 + root.Step * 313 + i * 7717));
                var x = root;
                for (int j = 0; j < 72; j++)
                {
                    if (Stopwatch.GetTimestamp() >= until) return -1;
                    var a = j == 0 ? first : planner.Best(top, x).Action;
                    if (a == CraftAction.None || Simulator.Check(finish, x, a) != ActionError.None) break;
                    x = Simulator.Step(finish, x, a, ref rng);
                    if (!Simulator.IsFinished(finish, x)) continue;
                    if (x.Progress >= finish.MaxProgress && x.Quality >= top.MinimumQuality) mask |= 1 << i;
                    break;
                }
            }
            return mask;
        }
        var opponent = Task.Run(() => Run(alternative));
        int left = Run(incumbent);
        long spare = until - Stopwatch.GetTimestamp();
        if (left < 0 || spare <= 0 || !opponent.Wait(TimeSpan.FromSeconds((double)spare / Stopwatch.Frequency))
            || opponent.Result < 0 || Stopwatch.GetTimestamp() >= until) { Skipped++; return false; }
        int right = opponent.Result;
        int wins = System.Numerics.BitOperations.PopCount((uint)(right & ~left));
        int losses = System.Numerics.BitOperations.PopCount((uint)(left & ~right));
        if (wins < 2 || losses != 0) { Uncertain++; return false; }
        return true;
    }
}
