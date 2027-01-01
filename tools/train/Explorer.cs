using SirenCraft.Core;
using SirenCraft.Solver;

namespace SirenCraft.Training;

/// <summary>
/// 自己制作、自己打分。每经过一个状态，就把全部动作、全部球色展开一层重新估值，作为网络的新目标；
/// 实际走到的后续再按 λ 往回修正。一部分局从随机中间状态开始，让少见的局面也学得到。
/// </summary>
public sealed class Explorer(Curriculum curriculum)
{
    private const int MaxSteps = 120;
    private const float MaxSeconds = MaxSteps * ValueNet.TimeStep;

    public float Lambda = 0.7f;
    public double Epsilon = 0.08;
    public double RandomStarts = 0.3;
    /// <summary>有多少局会出两题、只练胜负更难料的那题：稳赢和必输的局学不到多少</summary>
    public double Contested = 0.6;
    /// <summary>不禁技能、从头开始的局：各技能用到过的局数，下标 0 是总局数</summary>
    public readonly long[] Used = new long[ActionInfo.Count + 1];

    public (List<Sample> Samples, int Games) Generate(Planner planner, int samples, ulong seed)
    {
        var rng = new Rng(seed);
        var all = new List<Sample>(samples + 100);
        var path = new List<(CraftState After, Estimate Backup, Estimate Value, bool Greedy)>();
        var games = 0;
        while (all.Count < samples)
        {
            games++;
            var s = curriculum.Draw(ref rng);
            if (rng.NextDouble() < Contested && curriculum.Draw(ref rng) is var other && other.Expert == s.Expert && Doubt(planner, other) > Doubt(planner, s)) s = other;
            var random = rng.NextDouble() < RandomStarts;
            var st = random ? RandomState(s, ref rng) : Simulator.Initial(s);
            path.Clear();
            var greedy = true;
            var used = 1UL;
            if (random)
            {
                var a = st;
                st.Condition = Draw(s, a, ref rng);
                path.Add((a, planner.Backup(s, a), planner.Value(s, a), true));
            }
            for (var step = 0; step < MaxSteps && !Simulator.IsFinished(s, st); step++)
            {
                var best = planner.Best(s, st);
                var action = best.Action;
                greedy = true;
                used |= 1UL << (int)action;
                if (rng.NextDouble() < Epsilon) { action = Explore(planner, s, st, best, ref rng); greedy = action == best.Action; }
                var success = rng.NextDouble() < Simulator.SuccessRate(st, action);
                if (Planner.KeepsCondition(s, action))
                {
                    st = Simulator.Apply(s, st, action, true, st.Condition);
                    if (path.Count > 0 && !greedy) path[^1] = path[^1] with { Greedy = false };
                    continue;
                }
                if (path.Count > 0) path[^1] = path[^1] with { Greedy = path[^1].Greedy && greedy };
                var after = Planner.After(s, st, action, success);
                path.Add((after, planner.Backup(s, after), planner.Value(s, after), true));
                st = after;
                if (!Simulator.IsFinished(s, st)) st.Condition = Draw(s, after, ref rng);
            }

            if (!random && s.Banned == 0)
                for (var i = 0; i < Used.Length; i++) if ((used >> i & 1) != 0) Interlocked.Increment(ref Used[i]);

            // 从后往前：目标 = 展开一层的估值 + λ ×（后续目标 − 后续估值），中途换过动作就不往前传
            // 拖到步数上限还没结束的按失败算
            var correction = Simulator.IsFinished(s, st) || path.Count == 0 ? 0 : -path[^1].Value.Value;
            var timeCorrection = 0f;
            for (var i = path.Count - 1; i >= 0; i--)
            {
                var p = path[i];
                if (Simulator.IsFinished(s, p.After)) { correction = timeCorrection = 0; continue; }
                var target = Math.Clamp(p.Backup.Value + (p.Greedy ? Lambda * correction : 0), 0, 1);
                correction = target - p.Value.Value;
                var seconds = Math.Clamp(p.Backup.Seconds + (p.Greedy ? Lambda * timeCorrection : 0), 1, MaxSeconds);
                timeCorrection = seconds - p.Value.Seconds;
                all.Add(new Sample { State = p.After, Spec = s, Target = target, Seconds = seconds / ValueNet.TimeUnit });
            }
        }
        return (all, games);
    }

    private static float Doubt(Planner planner, CraftSpec s) => planner.Best(s, Simulator.Initial(s)).Value is var v ? v * (1 - v) : 0;

    /// <summary>探索时偏向看起来不差的动作。</summary>
    private static CraftAction Explore(Planner planner, CraftSpec s, in CraftState st, Choice best, ref Rng rng)
    {
        var list = new Planner.Actions();
        var n = Planner.Candidates(s, st, ref list);
        Span<double> w = stackalloc double[n];
        var sum = 0.0;
        for (var i = 0; i < n; i++) sum += w[i] = Math.Exp((planner.ValueOf(s, st, list[i]).Value - best.Value) / Math.Max(0.02, 0.1 * best.Value)) + 0.02;
        var roll = rng.NextDouble() * sum;
        for (var i = 0; i < n; i++) if ((roll -= w[i]) < 0) return list[i];
        return best.Action;
    }

    private static Condition Draw(CraftSpec s, in CraftState after, ref Rng rng)
        => (Condition)Curriculum.Pick(Planner.NextOdds(s, after), rng.NextDouble());

    private static CraftState RandomState(CraftSpec s, ref Rng r)
    {
        double u = r.NextDouble(), v = r.NextDouble();
        double Can(CraftAction a, double chance) => s.CanUse(a) ? chance : 0; // 用不了的技能不会留下效果
        byte Buff(ref Rng r, double chance, int max) => (byte)(r.NextDouble() < chance ? 1 + r.Next(max) : 0);
        var st = new CraftState
        {
            Step = 2, Progress = s.MaxProgress - Math.Max(1, (int)(u * u * s.MaxProgress)),
            Quality = r.Next(8) == 0 ? s.MinimumQuality : Math.Max(0, s.MinimumQuality - 1 - (int)(v * Math.Sqrt(v) * s.MinimumQuality)),
            Durability = (short)(5 * (1 + r.Next(s.MaxDurability / 5))), CP = (short)(r.NextDouble() * s.MaxCP),
            InnerQuiet = (byte)(r.Next(2) == 0 ? 10 : r.Next(11)), WasteNot = Buff(ref r, Math.Max(Can(CraftAction.WasteNot, 0.2), Can(CraftAction.WasteNot2, 0.2)), 10), Manipulation = Buff(ref r, Can(CraftAction.Manipulation, 0.35), 10), GreatStrides = Buff(ref r, Can(CraftAction.GreatStrides, 0.2), 5),
            Innovation = Buff(ref r, Math.Max(Can(CraftAction.Innovation, 0.35), Can(CraftAction.QuickInnovation, 0.1)), 6), Veneration = Buff(ref r, Can(CraftAction.Veneration, 0.15), 6), MuscleMemory = Buff(ref r, Can(CraftAction.MuscleMemory, 0.03), 7), Expedience = Buff(ref r, Can(CraftAction.DaringTouch, 0.08), 1),
            TrainedPerfectionReady = s.CanUse(CraftAction.TrainedPerfection) && r.Next(3) == 0, Combo = r.Next(6) == 0 ? (Combo)(1 + r.Next(3)) : Combo.None, MaterialMiracleLeft = (byte)(s.CanUse(CraftAction.MaterialMiracle) ? r.Next(s.MaterialMiracleCharges + 1) : 0), SteadyHandLeft = (byte)(s.CanUse(CraftAction.SteadyHand) ? r.Next(s.SteadyHandCharges + 1) : 0),
        };
        if (r.Next(9) == 0 && s.ConditionOdds[(int)Condition.Robust] > 0) st.Condition = Condition.Sturdy;
        else if (!s.Expert && r.Next(4) == 0) st.Condition = r.Next(6) == 0 ? Condition.Poor : Planner.CertainlyNormal;
        else if (r.Next(6) == 0 && s.ConditionOdds[(int)Condition.GoodOmen] > 0) st.Condition = Condition.Good;
        if (s.CanUse(CraftAction.MaterialMiracle) && st.MaterialMiracleLeft < s.MaterialMiracleCharges && r.Next(2) == 0) (st.MaterialMiracleMs, st.Condition) = (1250 * (1 + r.Next(36)), Condition.Normal);
        if (s.CanUse(CraftAction.SteadyHand) && st.SteadyHandLeft < s.SteadyHandCharges && r.Next(2) == 0) st.SteadyHand = (byte)(1 + r.Next(5));
        st.TrainedPerfectionActive = s.CanUse(CraftAction.TrainedPerfection) && !st.TrainedPerfectionReady && r.Next(8) == 0;
        if (s.Specialist)
        {
            st.CarefulObservationLeft = (byte)r.Next(4); st.HeartAndSoulReady = r.Next(2) == 0; st.QuickInnovationLeft = (byte)r.Next(2);
            if (!s.CanUse(CraftAction.CarefulObservation)) st.CarefulObservationLeft = 0;
            if (!s.CanUse(CraftAction.HeartAndSoul)) st.HeartAndSoulReady = false;
            if (!s.CanUse(CraftAction.QuickInnovation)) st.QuickInnovationLeft = 0;
        }
        return st;
    }
}
