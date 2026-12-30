using SirenCraft.Core;
using static SirenCraft.Core.CraftAction;

namespace SirenCraft.Solver;

// For an unfavourable run of conditions, how much progress can the remaining
// resources buy? A memo entry is either a demonstrated lower bound or a closed
// maximum for this move subset. Missing an answer never authorizes a gamble.
internal sealed class ResourcePlan
{
    private readonly CraftSpec spec;
    private readonly CraftSpec infinite;
    private readonly record struct Entry(int Gain, CraftAction First, bool Closed);
    private readonly Dictionary<ulong, Entry> memo = new();
    private static readonly CraftAction[] Moves = [MuscleMemory,RapidSynthesis,SteadyHand,IntensiveSynthesis,
        TrainedPerfection,Veneration,Groundwork,CarefulSynthesis,BasicSynthesis,PrudentSynthesis,ImmaculateMend,
        MastersMend,WasteNot2,WasteNot];
    private int budget;
    internal ProofClock? Clock;

    public ResourcePlan(CraftSpec spec)
    {
        this.spec = spec;
        infinite = spec.With(maxProgress: 1000000);
    }

    // All states use Normal, no quality goal, and no new observed procs.
    // CP, durability and durations come from level-100 simulator states.
    private static ulong Key(in CraftState x, bool locked)
    {
        ulong k = (ushort)x.CP + (locked ? 32768UL : 0UL);
        k = k * 65536 + (ushort)x.Durability;
        k = k * 16 + x.WasteNot;
        k = k * 16 + x.Veneration;
        k = k * 16 + x.Manipulation;
        k = k * 16 + x.MuscleMemory;
        k = k * 16 + x.SteadyHand;
        k = k * 256 + x.SteadyHandLeft;
        return k * 16 + (x.Step == 1 ? 8UL : 0) + (x.TrainedPerfectionReady ? 4UL : 0) +
            (x.TrainedPerfectionActive ? 2UL : 0) + (x.HeartAndSoulActive ? 1UL : 0);
    }

    private int Max(CraftState state, int need, bool locked = false)
    {
        Clock?.Check();
        if (need <= 0 || state.Durability <= 0) return 0;
        ulong key = Key(state, locked);
        memo.TryGetValue(key, out var best);
        if (best.Closed || best.Gain >= need || budget <= 0) return best.Gain;
        budget--;
        foreach (var a in Moves)
        {
            if (a == MuscleMemory && state.Step != 1 ||
               a == RapidSynthesis && state.SteadyHand == 0 ||
               a == SteadyHand && (state.SteadyHand > 0 || state.SteadyHandLeft == 0) ||
               a == IntensiveSynthesis && !state.HeartAndSoulActive ||
               a == TrainedPerfection && !state.TrainedPerfectionReady ||
               a == Veneration && state.Veneration > 0 ||
               a is ImmaculateMend or MastersMend && state.Durability > 20 ||
               a is WasteNot or WasteNot2 && state.WasteNot > 0 ||
               a == PrudentSynthesis && locked ||
               Simulator.Check(infinite, state, a) != ActionError.None ||
               Simulator.SuccessRate(state, a) < 1) continue;
            var next = Simulator.Apply(infinite, state, a, true, Condition.Normal);
            int gain = next.Progress;
            next.Progress = 0;
            // A future Primed can extend a newly cast Waste Not. Do not rely on
            // Prudent Synthesis becoming available on its nominal expiry.
            gain += Max(next, need - gain, locked || a is WasteNot or WasteNot2);
            if (gain > best.Gain) best = new(gain, a, false);
            if (gain >= need || budget <= 0) break;
        }
        if (best.Gain < need && budget > 0) best = best with { Closed = true };
        memo[key] = best;
        return best.Gain;
    }

    public bool Find(CraftState st, Span<CraftAction> path, out int length)
    {
        length = 0;
        if (st.Durability <= 0 || st.Progress >= spec.MaxProgress) return false;
        st.Condition = Condition.Normal;
        if (memo.Count > 320000) memo.Clear();
        int left = spec.MaxProgress - st.Progress;
        budget = st.Step == 1 ? 1600000 : 60000;
        var start = st with { Progress = 0, FinalAppraisal = 0 };
        int reachable = Max(start, left);
        if (reachable < left) return false;
        // Rebuild on the real simulator: last-hit durability, actual caps and
        // Final Appraisal take precedence over the relaxed progress bound.
        bool locked = false;
        while (length < path.Length && st.Durability > 0 && memo.TryGetValue(Key(st, locked), out var choice))
        {
            var a = choice.First;
            if (a == None || Simulator.Check(spec, st, a) != ActionError.None || Simulator.SuccessRate(st, a) < 1) break;
            path[length++] = a;
            locked |= a is WasteNot or WasteNot2;
            st = Simulator.Apply(spec, st, a, true, Condition.Normal);
            if (st.Progress >= spec.MaxProgress) return true;
        }
        length = 0;
        return false;
    }
}
