using SirenCraft.Core;

namespace SirenCraft.Solver;

/// <summary>
/// 把"动作之后、球色揭晓之前"的状态变成价值网络的输入。
/// 进展和品质换算成"还差多少倍基础值"，所以换装备只是换输入，不用重新训练。
/// 连续量用折线插值：落在两个刻度之间时，两个刻度各占一部分权重。
/// </summary>
public static class Encoder
{
    /// <summary>一个状态最多激活的输入个数</summary>
    public const int MaxActive = 128;

    private sealed class Scale
    {
        private readonly float[] _knots, _inverse;
        private readonly byte[] _bucket;
        private readonly float _perUnit;
        public readonly int Offset;
        public int Count => _knots.Length;

        public Scale(ref int offset, float perUnit, params (float To, float Step)[] segments)
        {
            var k = new List<float> { 0 };
            foreach (var (to, step) in segments)
                while (k[^1] + step <= to + 1e-4f) k.Add(k[^1] + step);
            _knots = [.. k];
            _inverse = [.. k.Zip(k.Skip(1), (a, b) => 1 / (b - a))];
            _perUnit = perUnit;
            // 每个小格至多跨一个刻度（刻度间距都是格宽的整数倍），直接查到所在区间
            _bucket = [.. Enumerable.Range(0, (int)Math.Round(k[^1] * perUnit)).Select(i => (byte)(k.FindLastIndex(x => x <= (i + 0.001f) / perUnit)))];
            Offset = offset;
            offset += k.Count;
        }

        public void Add(float x, Span<int> index, Span<float> weight, ref int n)
        {
            var b = (int)(x * _perUnit);
            if (b >= _bucket.Length) { index[n] = Offset + _knots.Length - 1; weight[n++] = 1; return; }
            int i = _bucket[b];
            var f = (x - _knots[i]) * _inverse[i];
            index[n] = Offset + i; weight[n++] = 1 - f;
            index[n] = Offset + i + 1; weight[n++] = f;
        }
    }

    private static readonly Scale Quality, Progress, Durability, CP, Miracle, MaxDurability;
    private static readonly int InnerQuiet, StridesInnovation, WasteNot, Manipulation, Veneration, MuscleMemory, FinalAppraisal, Expedience, Perfection, Combos,
        NextSturdy, NextGood, NextPoor, NextNormal, Observations, Heart, Quick, Finishers, MiracleLeft, SteadyLeft, SteadyHand, Odds, StrongGood, Unlocks, Bans;
    /// <summary>
    /// 定下网络输入时各技能几级学会，按 <see cref="CraftAction"/> 排。这是网络文件的格式，不跟着数据改：游戏里改了等级，换的只是哪一格什么时候点亮。
    /// 新技能往后加，等级比这里都高时格子加在末尾，旧网络可以接着练。
    /// </summary>
    private static readonly byte[] LearnedAt = [0, 1, 62, 9, 72, 78, 88, 54, 5, 18, 68, 9, 96, 71, 53, 66, 90, 92, 69, 50, 80, 76, 15, 26, 21, 15, 47, 65, 7, 98, 13, 13, 42, 100, 55, 86, 96, 0, 0];
    /// <summary>等级那一块每格对应的等级：学会技能的，加上几个只提高效率的</summary>
    private static readonly int[] UnlockLevels = [.. LearnedAt.Select(l => (int)l).Concat([31, 63, 82, 86, 94]).Where(l => l > 1).Distinct().Order()];
    private static readonly CraftAction[][] UnlockSkills = [.. UnlockLevels.Select(l => Enumerable.Range(1, LearnedAt.Length - 1).Where(a => LearnedAt[a] == l).Select(a => (CraftAction)a).ToArray())];
    /// <summary>这一格的技能有没有能指望的：还没学会、没做掌握的任务、全都设成了不用、游戏里已经没有了，都不点亮。</summary>
    private static bool Unlocked(CraftSpec s, int slot)
    {
        if (UnlockSkills[slot] is not { Length: > 0 } skills) return s.Level >= UnlockLevels[slot];
        foreach (var a in skills)
            if (s.Level >= ActionInfo.Of(a).Level && !s.IsBanned(a) && (a != CraftAction.Manipulation || s.ManipulationUnlocked)) return true;
        return false;
    }
    // 增益比定下网络输入时更久：网络没有对应的格子，按最久的那格估，重新训练前先这样用
    private const int MostStrides = 5, MostInnovation = 6, MostWasteNot = 10, MostManipulation = 10, MostVeneration = 6, MostMuscle = 7;
    private static readonly bool Longer = ActionInfo.TurnsOf(CraftAction.GreatStrides) + 2 > MostStrides || ActionInfo.TurnsOf(CraftAction.Innovation) + 2 > MostInnovation || ActionInfo.TurnsOf(CraftAction.WasteNot2) + 2 > MostWasteNot
        || ActionInfo.TurnsOf(CraftAction.Manipulation) + 2 > MostManipulation || ActionInfo.TurnsOf(CraftAction.Veneration) + 2 > MostVeneration || ActionInfo.TurnsOf(CraftAction.MuscleMemory) + 2 > MostMuscle
        || ActionInfo.Of(CraftAction.CarefulObservation).Uses > 3;
    private static byte Cut(byte v, int most) => (byte)Math.Min(v, most);
    private const int MaxCharges = 4;
    private const float OddsScale = 4;
    public static readonly int Size;
    /// <summary>每块输入的名字、起点、长度，随网络一起存。以后加技能或球色，旧网络按名字对上号就能接着练；已有的块只能在末尾加长。</summary>
    public static readonly (string Name, int Offset, int Size)[] Layout;

    static Encoder()
    {
        var n = 0;
        var layout = new List<(string, int, int)>();
        Scale Line(string name, float perUnit, params (float, float)[] segments) { var from = n; var x = new Scale(ref n, perUnit, segments); layout.Add((name, from, n - from)); return x; }
        int Block(string name, int size) { layout.Add((name, n, size)); n += size; return n - size; }
        Quality = Line("品质", 2, (24, 1), (50, 2), (102, 4), (150, 6));
        Progress = Line("进展", 5, (6, 0.6f), (18, 1.2f), (42, 3), (66, 4));
        Durability = Line("耐久", 1, (80, 5));
        CP = Line("制作力", 0.25f, (120, 8), (400, 20), (840, 40));
        Miracle = Line("奇迹之材剩余", 1, (36, 4));
        MaxDurability = Line("最大耐久", 1, (80, 10));
        InnerQuiet = Block("内静", 11); StridesInnovation = Block("阔步×改革", (MostStrides + 1) * (MostInnovation + 1)); WasteNot = Block("俭约", MostWasteNot + 1); Manipulation = Block("掌握", MostManipulation + 1); Veneration = Block("崇敬", MostVeneration + 1);
        MuscleMemory = Block("坚信", MostMuscle + 1); FinalAppraisal = Block("最终确认", 2); Expedience = Block("良机", 1); Perfection = Block("绝技", 2); Combos = Block("连击", 4);
        NextSturdy = Block("下一球色结实", 1); NextGood = Block("下一球色高品质", 1); NextPoor = Block("下一球色低品质", 1); NextNormal = Block("下一球色通常", 1); Observations = Block("设计变动", 4); Heart = Block("专心致志", 2); Quick = Block("快速改革", 1);
        Finishers = Block("一下做完", 3); MiracleLeft = Block("奇迹之材次数", MaxCharges + 1); SteadyLeft = Block("宇宙稳手次数", MaxCharges + 1); SteadyHand = Block("宇宙稳手", 6);
        Odds = Block("球色概率", 11); StrongGood = Block("高品质加强", 1); Unlocks = Block("等级", UnlockLevels.Length);
        Bans = Block("禁用技能", ActionInfo.Count);
        Layout = [.. layout];
        Size = n;
    }

    /// <summary>整局不变的输入：球色概率、最大耐久、主手、等级、禁用的技能。每局只需算一次。</summary>
    public static int EncodeCraft(CraftSpec s, Span<int> index, Span<float> weight)
    {
        var n = 0;
        MaxDurability.Add(s.MaxDurability, index, weight, ref n);
        for (var c = 0; c < s.ConditionOdds.Length; c++)
            if (s.ConditionOdds[c] > 0) { index[n] = Odds + c; weight[n++] = (float)s.ConditionOdds[c] * OddsScale; }
        if (s.GoodMultiplier > 1.6f) { index[n] = StrongGood; weight[n++] = 1; }
        for (var i = 0; i < UnlockLevels.Length; i++)
            if (Unlocked(s, i)) { index[n] = Unlocks + i; weight[n++] = 1; }
        // 掌握已经由等级那一块表示：不用和没学会是一回事。本来就没有的技能，禁不禁都一样，不点亮。
        // 游戏里删掉的技能，对网络来说就是到了等级却不许用
        if ((s.Banned | ActionInfo.Missing) != 0)
            for (var a = (CraftAction)1; (int)a <= ActionInfo.Count; a++)
                if (s.IsBanned(a) && a != CraftAction.Manipulation && s.Knows(a, ActionInfo.Of(a).Exists ? ActionInfo.Of(a).Level : LearnedAt[(int)a])) { index[n] = Bans + (int)a - 1; weight[n++] = 1; }
        return n;
    }

    /// <summary>
    /// <paramref name="a"/> 的 Condition 是"下一球色怎么来"的记号，见 <see cref="Planner.After"/>。返回激活个数。
    /// </summary>
    public static int Encode(CraftSpec s, in CraftState a, Span<int> index, Span<float> weight)
        => !Longer ? EncodeFitting(s, a, index, weight) : EncodeFitting(s, a with
        {
            GreatStrides = Cut(a.GreatStrides, MostStrides), Innovation = Cut(a.Innovation, MostInnovation), WasteNot = Cut(a.WasteNot, MostWasteNot), Manipulation = Cut(a.Manipulation, MostManipulation),
            Veneration = Cut(a.Veneration, MostVeneration), MuscleMemory = Cut(a.MuscleMemory, MostMuscle), CarefulObservationLeft = Cut(a.CarefulObservationLeft, 3),
        }, index, weight);

    private static int EncodeFitting(CraftSpec s, in CraftState a, Span<int> index, Span<float> weight)
    {
        var n = 0;
        var left = s.MaxProgress - a.Progress;
        Quality.Add(Math.Max(0, s.MinimumQuality - a.Quality) / (float)s.BaseQuality, index, weight, ref n);
        Progress.Add(left / (float)s.BaseProgress, index, weight, ref n);
        Durability.Add(a.Durability, index, weight, ref n);
        CP.Add(a.CP, index, weight, ref n);

        void On(int i, Span<int> index, Span<float> weight) { index[n] = i; weight[n++] = 1; }
        On(InnerQuiet + a.InnerQuiet, index, weight);
        On(StridesInnovation + a.GreatStrides * (MostInnovation + 1) + a.Innovation, index, weight);
        On(WasteNot + a.WasteNot, index, weight);
        On(Manipulation + a.Manipulation, index, weight);
        On(Veneration + a.Veneration, index, weight);
        On(MuscleMemory + a.MuscleMemory, index, weight);
        On(Combos + (int)a.Combo, index, weight);
        if (a.FinalAppraisal > 0) On(FinalAppraisal + (a.FinalAppraisal > 1 ? 1 : 0), index, weight);
        if (a.Expedience > 0) On(Expedience, index, weight);
        if (a.TrainedPerfectionReady) On(Perfection, index, weight);
        if (a.TrainedPerfectionActive) On(Perfection + 1, index, weight);
        if (a.Condition == Condition.Sturdy) On(NextSturdy, index, weight);
        if (a.Condition == Condition.Good) On(NextGood, index, weight);
        if (a.Condition == Condition.Poor) On(NextPoor, index, weight);
        if (a.Condition == Planner.CertainlyNormal) On(NextNormal, index, weight);
        if (a.CarefulObservationLeft > 0) On(Observations + a.CarefulObservationLeft, index, weight);
        if (a.HeartAndSoulReady) On(Heart, index, weight);
        if (a.HeartAndSoulActive) On(Heart + 1, index, weight);
        if (a.QuickInnovationLeft > 0) On(Quick, index, weight);
        if (a.MaterialMiracleLeft > 0) On(MiracleLeft + Math.Min(MaxCharges, (int)a.MaterialMiracleLeft), index, weight);
        if (a.SteadyHandLeft > 0) On(SteadyLeft + Math.Min(MaxCharges, (int)a.SteadyHandLeft), index, weight);
        // 网络训练时稳手最多 3 次，4、5 次没见过，按 3 次估；重新训练后可以去掉
        if (a.SteadyHand > 0) On(SteadyHand + Math.Min(3, (int)a.SteadyHand), index, weight);
        if (a.MaterialMiracleMs > 0) Miracle.Add(a.MaterialMiracleMs / 1250f, index, weight, ref n);
        // 不带增益时一下就能做完：制作、模范制作、坯料制作
        if (left * 100L <= s.BaseProgress * 120L) On(Finishers, index, weight);
        else if (left * 100L <= s.BaseProgress * 180L) On(Finishers + 1, index, weight);
        else if (left * 100L <= s.BaseProgress * 360L) On(Finishers + 2, index, weight);
        return n;
    }
}
