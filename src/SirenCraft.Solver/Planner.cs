using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using SirenCraft.Core;

namespace SirenCraft.Solver;

/// <summary>一个动作和按它走下去的判断。</summary>
public readonly record struct Choice(CraftAction Action, Estimate Estimate)
{
    public float Value => Estimate.Value;
    public float Seconds => Estimate.Seconds;
}

/// <summary>
/// 用价值函数挑动作。价值定义在"动作之后、球色揭晓之前"的状态上，因此成败与下一球色都按概率精确加权，不抽样。
/// 不保存每次制作的信息，可多线程共用。
/// </summary>
public sealed class Planner(ValueNet net)
{
    private readonly float GambleCost = net.GambleCost;
    /// <summary>各技能按耗时打的折扣</summary>
    private readonly float[] _discount = [.. Enum.GetValues<CraftAction>().Order().Select(a => MathF.Pow(net.TimeFactor, ActionInfo.Of(a).Seconds / ValueNet.TimeStep))];

    /// <summary>用一次这个动作要付的代价：占一步，加上赌概率。</summary>
    private float Price(CraftAction a, float p) => _discount[(int)a] * (1 - GambleCost * (1 - p));

    public ValueNet Net { get; } = net;

    /// <summary>这个线程一共让网络看过多少个局面</summary>
    public static long Evaluated => _evaluated;
    [ThreadStatic] private static long _evaluated;

    // 分档目标会在十来个条件之间来回切换，都留着
    [ThreadStatic] private static (ValueNet Net, CraftSpec Spec, float[] Start)[]? _recent;
    [ThreadStatic] private static int _oldest;

    private float[] Start(CraftSpec s)
    {
        var recent = _recent ??= new (ValueNet, CraftSpec, float[])[16];
        foreach (ref var x in recent.AsSpan()) if (x.Spec == s && x.Net == Net) return x.Start;
        ref var slot = ref recent[_oldest++ % recent.Length];
        slot = (Net, s, Net.Prepare(s));
        return slot.Start;
    }

    [InlineArray(40)]
    public struct Actions { private CraftAction _0; }

    /// <summary>
    /// 每多花一秒愿意付出多少成功率，在训练时已经计入的 <see cref="ValueNet.TimeFactor"/> 之外再加。
    /// 用时单独估计，所以这个取舍可以随时调，不用重新训练。
    /// </summary>
    public float TimePrice { get; init; }
    /// <summary>实战用的 <see cref="TimePrice"/>：实测能省约 1.5 秒而成功率不降。训练时为 0。</summary>
    public const float UsualTimePrice = 0.0004f;

    /// <summary>第二层往后，每层最多展开几个动作</summary>
    public int Inner { get; init; } = 2;

    // 仅供独立的保底求解器使用。正常路径保持原有叶节点估值。
    internal bool GuardedEstimates { get; init; }

    /// <summary>只差最后一下"制作"</summary>
    private Estimate Finish => new(_discount[(int)CraftAction.BasicSynthesis], ActionInfo.Of(CraftAction.BasicSynthesis).Seconds);

    private float Score(Estimate e) => e.Value - TimePrice * e.Seconds;

    /// <summary>球色揭晓前的状态值多少。</summary>
    public Estimate Value(CraftSpec s, in CraftState a)
    {
        if (s.Ladder is { } ladder)
        {
            // 总价值 = 每一档的把握 × 这一档多出来的价值。冲高档不成时低档仍然算数，所以不会过早放弃，也不会孤注一掷
            var sum = default(Estimate);
            for (var i = 0; i < ladder.Length; i++)
            {
                var gain = ladder[i].Gain;
                // 已经够到的各档，剩下的都只是做完，算一次就行
                while (i + 1 < ladder.Length && ladder[i + 1].Goal.MinimumQuality <= a.Quality) gain += ladder[++i].Gain;
                sum += gain * Value(ladder[i].Goal, a);
            }
            return sum;
        }
        if (a.Progress >= s.MaxProgress) return new(a.Quality >= s.MinimumQuality ? 1 : 0, 0);
        if (a.Durability <= 0) return default;
        if (a.Quality >= s.MinimumQuality && (!GuardedEstimates ? s.MaxProgress - a.Progress <= s.BaseProgress : CanFinishNext(s, a))) return Finish;
        Span<int> index = stackalloc int[Encoder.MaxActive];
        Span<float> weight = stackalloc float[Encoder.MaxActive];
        var n = Encoder.Encode(s, a, index, weight);
        _evaluated++;
        return Net.Evaluate(Start(s), index[..n], weight[..n]);
    }

    // 用通常球色给出进展下界。最终确认会把进展截到差 1，不能算作收尾。
    // 这些制作技能的动作耗时相同，且不会因下一球色变差而失效。
    private static bool CanFinishNext(CraftSpec s, in CraftState after)
    {
        if (after.FinalAppraisal > 0) return false;
        var st = after with { Condition = Condition.Normal };
        int left = s.MaxProgress - st.Progress;
        bool Enough(CraftAction action) => Simulator.Check(s, st, action) == ActionError.None
            && Simulator.ProgressGain(s, st, action) >= left;
        return Enough(CraftAction.BasicSynthesis) || Enough(CraftAction.CarefulSynthesis)
            || Enough(CraftAction.Groundwork) || st.SteadyHand > 0 && Enough(CraftAction.RapidSynthesis);
    }

    /// <summary>"下一球色必定是通常"的记号。借用最高品质，因为没有哪种球色之后必定是它。</summary>
    public const Condition CertainlyNormal = Condition.Excellent;

    /// <summary>
    /// 执行动作，结果里的球色改写成"下一球色怎么来"的记号：通常 = 随机，<see cref="CertainlyNormal"/> = 必为通常，
    /// 别的 = 必定是它（强韧之后是结实，好兆头之后是高品质，最高品质之后是低品质）。
    /// </summary>
    public static CraftState After(CraftSpec s, in CraftState st, CraftAction a, bool success)
    {
        var after = Simulator.Apply(s, st, a, success, st.Condition switch
        {
            Condition.Robust => Condition.Sturdy, Condition.GoodOmen => Condition.Good, Condition.Excellent => Condition.Poor, Condition.Poor => CertainlyNormal,
            Condition.Good when s.GoodReturnsToNormal => CertainlyNormal, _ => Condition.Normal,
        });
        if (after.MaterialMiracleMs > 0) after.Condition = Condition.Normal; // 奇迹之材期间只出六种有利状态
        return after;
    }

    /// <summary><see cref="After"/> 的结果接下来各球色的概率。</summary>
    public static ReadOnlySpan<double> NextOdds(CraftSpec s, in CraftState after)
        => after.MaterialMiracleMs > 0 ? s.MiracleOdds : after.Condition == Condition.Normal ? s.ConditionOdds : s.Certain(after.Condition == CertainlyNormal ? Condition.Normal : after.Condition);

    /// <summary>这个动作不改变球色，用完马上还要选下一个动作。</summary>
    public static bool KeepsCondition(CraftSpec s, CraftAction a) => !Simulator.ChangesCondition(s, a);

    /// <summary>把成败两种结果合起来，再算上这一步的代价。</summary>
    private Estimate Combine(CraftAction a, float p, Estimate success, Estimate failure)
    {
        var e = p < 1 ? p * success + (1 - p) * failure : success;
        return new(e.Value * Price(a, p), e.Seconds + ActionInfo.Of(a).Seconds);
    }

    /// <summary>在已知球色的状态下用某个动作的价值。</summary>
    public Estimate ValueOf(CraftSpec s, in CraftState st, CraftAction a)
        => ValueOf(s, st, a, null);

    // 不同球色可能得到完全相同的后状态。只在同一次 Average 的叶层共享；
    // 此时目标、网络都固定，成功率和耗时仍由每个动作单独结算。
    [ThreadStatic] private static Dictionary<CraftState, Estimate>? _leaves;

    private Estimate Leaf(CraftSpec s, in CraftState after, Dictionary<CraftState, Estimate>? leaves)
    {
        if (leaves == null) return Value(s, after);
        ref var value = ref CollectionsMarshal.GetValueRefOrAddDefault(leaves, after, out var found);
        if (!found) value = Value(s, after);
        return value;
    }

    private Estimate ValueOf(CraftSpec s, in CraftState st, CraftAction a, Dictionary<CraftState, Estimate>? leaves)
    {
        if (KeepsCondition(s, a)) return Combine(a, 1, Best(s, Simulator.Apply(s, st, a, true, st.Condition), a, leaves).Estimate, default);
        var p = (float)Simulator.SuccessRate(st, a);
        return Combine(a, p, Leaf(s, After(s, st, a, true), leaves), p < 1 ? Leaf(s, After(s, st, a, false), leaves) : default);
    }

    /// <summary>已知球色时的最好动作。<paramref name="previous"/> 是刚用过的不改变球色的动作。</summary>
    public Choice Best(CraftSpec s, in CraftState st, CraftAction previous = CraftAction.None)
        => Best(s, st, previous, null);

    private Choice Best(CraftSpec s, in CraftState st, CraftAction previous, Dictionary<CraftState, Estimate>? leaves)
    {
        if (Simulator.IsFinished(s, st)) return new(CraftAction.None, Value(s, st));
        var actions = new Actions();
        var n = Candidates(s, st, ref actions, previous);
        var (best, score) = (default(Choice), float.NegativeInfinity);
        for (var i = 0; i < n; i++)
        {
            var e = ValueOf(s, st, actions[i], leaves);
            if (Score(e) > score) (best, score) = (new(actions[i], e), Score(e));
        }
        return best;
    }

    /// <summary>对下一球色求期望：重新算一遍球色揭晓前的状态值多少，比直接问网络准。</summary>
    public Estimate Backup(CraftSpec s, in CraftState a) => Simulator.IsFinished(s, a) ? Value(s, a) : Average(s, a, 1, 0);

    private Estimate Average(CraftSpec s, in CraftState a, int depth, int width)
    {
        var st = a;
        var odds = NextOdds(s, a);
        // 普通配方的通常、高品质、最高品质对应不同的下一球色，不会重复。
        Dictionary<CraftState, Estimate>? leaves = null;
        if (GuardedEstimates && depth == 1 && a.Condition == Condition.Normal && (s.Expert || a.MaterialMiracleMs > 0))
        {
            leaves = _leaves ??= new(256);
            leaves.Clear();
        }
        var sum = default(Estimate);
        for (var c = 0; c < odds.Length; c++)
        {
            if (odds[c] <= 0) continue;
            st.Condition = (Condition)c;
            var best = leaves == null ? Search(s, st, depth, width) : Best(s, st, CraftAction.None, leaves);
            sum += (float)odds[c] * best.Estimate;
        }
        return sum;
    }

    /// <summary>
    /// 往后多看几层再决定。depth = 1 只问网络；2 把前几名各展开一层球色和动作；3 再多展开一层。<paramref name="seen"/> 收下展开过的各个动作。
    /// </summary>
    public Choice Search(CraftSpec s, in CraftState st, int depth, int width = 6, CraftAction previous = CraftAction.None, ICollection<Choice>? seen = null)
        => SearchUntil(s, st, depth, 0, width, previous, seen);

    internal Choice SearchUntil(CraftSpec s, in CraftState st, int depth, long rankUntil, int width = 6,
        CraftAction previous = CraftAction.None, ICollection<Choice>? seen = null)
    {
        if (depth <= 1 || Simulator.IsFinished(s, st)) return Best(s, st, previous);
        var actions = new Actions();
        var n = Candidates(s, st, ref actions, previous);
        if (n == 1 && !KeepsCondition(s, actions[0])) return new(actions[0], ValueOf(s, st, actions[0]));
        Span<float> rough = stackalloc float[n];
        for (var i = 0; i < n; i++) rough[i] = -Score(ValueOf(s, st, actions[i]));
        Span<CraftAction> order = actions;
        rough.Sort(order[..n]);

        var (best, score) = (default(Choice), float.NegativeInfinity);
        int limit = Math.Min(n, width);
        for (var i = 0; i < limit; i++)
        {
            // Only interrupt between fully evaluated root candidates.
            if (i > 0 && rankUntil != 0 && System.Diagnostics.Stopwatch.GetTimestamp() >= rankUntil) break;
            // 粗估差得太远的不再展开
            if (i > 0 && -rough[i] < score * 0.8f) break;
            var a = order[i];
            Estimate e;
            if (KeepsCondition(s, a)) e = Combine(a, 1, Search(s, Simulator.Apply(s, st, a, true, st.Condition), depth, width, a).Estimate, default);
            else
            {
                var p = (float)Simulator.SuccessRate(st, a);
                e = Combine(a, p, Expect(s, After(s, st, a, true), depth - 1, width), p < 1 ? Expect(s, After(s, st, a, false), depth - 1, width) : default);
            }
            seen?.Add(new(a, e));
            if (Score(e) > score) (best, score) = (new(a, e), Score(e));
        }
        return best;
    }

    private Estimate Expect(CraftSpec s, in CraftState a, int depth, int width)
        => Simulator.IsFinished(s, a) ? Value(s, a) : Average(s, a, depth, Math.Min(width, Inner));

    /// <summary>指定用某个动作，往后看 <paramref name="depth"/> 层的价值。各动作用同样的深度比较才公平，<see cref="Search"/> 只展开粗估靠前的几个。</summary>
    public Estimate Judge(CraftSpec s, in CraftState st, CraftAction a, int depth = 2, int width = 6)
    {
        if (depth <= 1) return ValueOf(s, st, a);
        if (KeepsCondition(s, a)) return Combine(a, 1, Search(s, Simulator.Apply(s, st, a, true, st.Condition), depth, width, a).Estimate, default);
        var p = (float)Simulator.SuccessRate(st, a);
        return Combine(a, p, Expect(s, After(s, st, a, true), depth - 1, width), p < 1 ? Expect(s, After(s, st, a, false), depth - 1, width) : default);
    }

    /// <summary>值得考虑的动作：去掉不能用的，和明显没有意义的（重复上增益、耐久几乎满时修理等）。</summary>
    public static int Candidates(CraftSpec s, in CraftState state, ref Actions list, CraftAction previous = CraftAction.None)
    {
        var st = state;
        var n = 0;
        var cp = st.CP;
        var pliant = st.Condition == Condition.Pliant;
        var proc = st.Condition is Condition.Good or Condition.Excellent || st.HeartAndSoulActive;
        var wantQuality = st.Quality < s.MinimumQuality;
        // 现在做完也有价值，不用非等品质到顶
        var mayFinish = st.Quality >= s.LowestQuality;
        var left = s.MaxProgress - st.Progress;
        var missing = s.MaxDurability - st.Durability;
        // 等级和制作力够就列入，其余条件由调用处判断
        void Add(CraftAction a, ref Actions list)
        {
            ref readonly var info = ref ActionInfo.Of(a);
            int cost = a is CraftAction.StandardTouch or CraftAction.AdvancedTouch ? Simulator.CPCost(st, a) : pliant ? (info.CP + 1) / 2 : info.CP;
            if (s.Level >= info.Level && cp >= cost && !s.IsBanned(a)) list[n++] = a;
        }

        // 专心致志不占作业次数也不会过期，等到真要用时再开不会更差
        if (previous == CraftAction.HeartAndSoul)
        {
            Add(CraftAction.IntensiveSynthesis, ref list);
            if (wantQuality) Add(CraftAction.PreciseTouch, ref list);
            Add(CraftAction.TricksOfTheTrade, ref list);
            if (st.QuickInnovationLeft > 0 && st.Innovation == 0 && wantQuality) Add(CraftAction.QuickInnovation, ref list);
            return n;
        }

        if (st.MaterialMiracleLeft > 0 && st.MaterialMiracleMs <= 0) Add(CraftAction.MaterialMiracle, ref list);
        if (st.Step == 1)
        {
            var before = n;
            if (!wantQuality || Simulator.ProgressGain(s, st, CraftAction.MuscleMemory) < left) Add(CraftAction.MuscleMemory, ref list);
            if (wantQuality && s.TrainedEyeAllowed) Add(CraftAction.TrainedEye, ref list);
            if (wantQuality) Add(CraftAction.Reflect, ref list);
            // 高难总是值得用起手技；普通配方有的几下就做完，不一定
            if (n > before && s.Expert)
            {
                if (st.QuickInnovationLeft > 0 && st.Innovation == 0 && wantQuality) Add(CraftAction.QuickInnovation, ref list);
                return n;
            }
        }

        if (previous != CraftAction.QuickInnovation)
        {
            bool Overshoots(CraftAction a) => Simulator.ProgressGain(s, st, a) >= left;
            if (previous == CraftAction.FinalAppraisal)
            {
                // 最终确认只在"这一下会提前做完"时有用
                void Finisher(CraftAction a, ref Actions list) { if (Overshoots(a)) Add(a, ref list); }
                Finisher(CraftAction.CarefulSynthesis, ref list);
                Finisher(CraftAction.RapidSynthesis, ref list);
                Finisher(CraftAction.Groundwork, ref list);
                Finisher(CraftAction.DelicateSynthesis, ref list);
                if (st.WasteNot == 0) Finisher(CraftAction.PrudentSynthesis, ref list);
                if (proc) Finisher(CraftAction.IntensiveSynthesis, ref list);
                return n;
            }
            if (st.FinalAppraisal == 0 && wantQuality && left > 1 && Overshoots(CraftAction.RapidSynthesis)) Add(CraftAction.FinalAppraisal, ref list);

            // 品质没到就做完等于失败，只留不会提前做完的制作
            void Synthesis(CraftAction a, ref Actions list) { if (mayFinish || st.FinalAppraisal > 0 && left > 1 || !Overshoots(a)) Add(a, ref list); }
            if (mayFinish || cp < 7 || s.Level < ActionInfo.Of(CraftAction.CarefulSynthesis).Level) Add(CraftAction.BasicSynthesis, ref list);
            else if (Overshoots(CraftAction.CarefulSynthesis) && !Overshoots(CraftAction.BasicSynthesis)) Add(CraftAction.BasicSynthesis, ref list);
            Synthesis(CraftAction.CarefulSynthesis, ref list);
            Synthesis(CraftAction.RapidSynthesis, ref list);
            Synthesis(CraftAction.Groundwork, ref list);
            if (st.WasteNot == 0) Synthesis(CraftAction.PrudentSynthesis, ref list);
            if (proc) Synthesis(CraftAction.IntensiveSynthesis, ref list);
            if (st.Veneration <= 1 && left * 100L > s.BaseProgress * 180L) Add(CraftAction.Veneration, ref list);
        }
        if (wantQuality)
        {
            Add(CraftAction.DelicateSynthesis, ref list);
            Add(CraftAction.BasicTouch, ref list);
            if (st.Combo == Combo.BasicTouch)
            {
                Add(CraftAction.StandardTouch, ref list);
                Add(CraftAction.RefinedTouch, ref list);
            }
            Add(CraftAction.AdvancedTouch, ref list);
            // 有良机时，游戏里仓促的按钮会变成冒进，不能再用仓促
            Add(st.Expedience > 0 ? CraftAction.DaringTouch : CraftAction.HastyTouch, ref list);
            Add(CraftAction.PreparatoryTouch, ref list);
            if (proc) Add(CraftAction.PreciseTouch, ref list);
            if (st.WasteNot == 0) Add(CraftAction.PrudentTouch, ref list);
            if (st.InnerQuiet == Simulator.MaxInnerQuiet) Add(CraftAction.TrainedFinesse, ref list);
            if (st.InnerQuiet >= 3) Add(CraftAction.ByregotsBlessing, ref list);
            if (st.GreatStrides <= 1) Add(CraftAction.GreatStrides, ref list);
            if (previous == CraftAction.QuickInnovation) return n;
            if (st.Innovation <= 1) Add(CraftAction.Innovation, ref list);
            if (st.QuickInnovationLeft > 0 && st.Innovation == 0) Add(CraftAction.QuickInnovation, ref list);
        }
        if (st.WasteNot <= 1)
        {
            Add(CraftAction.WasteNot, ref list);
            Add(CraftAction.WasteNot2, ref list);
        }
        if (st.Manipulation <= 3 && s.ManipulationUnlocked) Add(CraftAction.Manipulation, ref list);
        if (missing >= 20) Add(CraftAction.MastersMend, ref list);
        if (missing >= 35) Add(CraftAction.ImmaculateMend, ref list);
        Add(CraftAction.Observe, ref list);
        if (proc) Add(CraftAction.TricksOfTheTrade, ref list);
        if (st.TrainedPerfectionReady) Add(CraftAction.TrainedPerfection, ref list);
        if (st.SteadyHandLeft > 0 && st.SteadyHand == 0) Add(CraftAction.SteadyHand, ref list);
        if (st.CarefulObservationLeft > 0) Add(CraftAction.CarefulObservation, ref list);
        if (st.HeartAndSoulReady && !proc) Add(CraftAction.HeartAndSoul, ref list);
        return n;
    }
}
