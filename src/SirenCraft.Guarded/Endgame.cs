using SirenCraft.Core;

namespace SirenCraft.Solver;

/// <summary>给定最多三次按键，求在期限内完成且达到指定品质的最大概率。超期计 0，不使用网络。</summary>
public static class Endgame
{
    // 成功率相同优先保留原建议。Seconds 仅用作次级排序，走到已无达标可能的节点即停止计时。
    public readonly record struct Plan(CraftAction Action, double Chance, double Seconds);
    // 只在本线程一次求解中复用。同一局面在不同剩余步数下的价值不同。
    [ThreadStatic] private static Dictionary<(CraftState, int), Plan>? _memo;

    public static Plan Solve(CraftSpec s, in CraftState state, int moves, CraftAction preferred = CraftAction.None)
    {
        if (moves is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(moves));
        var memo = _memo ??= new(256);
        memo.Clear();
        return Best(s, state, moves, preferred, memo);
    }

    private static Plan Best(CraftSpec s, in CraftState st, int moves, CraftAction preferred,
        Dictionary<(CraftState, int), Plan> memo)
    {
        if (Simulator.IsFinished(s, st))
            return new(CraftAction.None, st.Progress >= s.MaxProgress && st.Quality >= s.MinimumQuality ? 1 : 0, 0);
        if (memo.TryGetValue((st, moves), out var old)) return old;
        Plan best = default;
        foreach (ref readonly var info in ActionInfo.All)
        {
            var action = info.Action;
            if (moves == 1 && (!info.Has(ActionTraits.Progress) || st.FinalAppraisal > 0 ||
                st.Quality < s.MinimumQuality && !info.Has(ActionTraits.Quality))) continue;
            if (action == CraftAction.HastyTouch && st.Expedience > 0) continue;
            if (Simulator.Check(s, st, action) != ActionError.None) continue;
            var p = Simulator.SuccessRate(st, action);
            double chance, seconds = info.Seconds;
            if (moves == 1)
            {
                if (Simulator.ProgressGain(s, st, action) < s.MaxProgress - st.Progress ||
                    st.Quality < s.MinimumQuality && Simulator.QualityGain(s, st, action) < s.MinimumQuality - st.Quality) continue;
                chance = p;
            }
            else
            {
                chance = 0;
                var odds = Simulator.NextConditionOdds(s, st, action);
                for (int success = 1; success >= 0; success--)
                {
                    var mass = success == 1 ? p : 1 - p;
                    if (mass <= 0) continue;
                    var next = Simulator.Apply(s, st, action, success == 1, st.Condition);
                    if (Simulator.IsFinished(s, next))
                    {
                        if (next.Progress >= s.MaxProgress && next.Quality >= s.MinimumQuality) chance += mass;
                        continue;
                    }
                    for (int i = 0; i < odds.Length; i++)
                    {
                        if (odds[i] <= 0) continue;
                        next.Condition = (Condition)i;
                        var child = Best(s, next, moves - 1, CraftAction.None, memo);
                        chance += mass * odds[i] * child.Chance;
                        seconds += mass * odds[i] * child.Seconds;
                    }
                }
            }
            if (chance <= 0) continue;
            if (chance > best.Chance + 1e-12 || Math.Abs(chance - best.Chance) <= 1e-12 &&
                (action == preferred || best.Action != preferred && seconds < best.Seconds))
                best = new(action, Math.Min(1, chance), seconds);
        }
        memo[(st, moves)] = best;
        return best;
    }
}
