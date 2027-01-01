using SirenCraft.Core;

namespace SirenCraft.Training;

/// <summary>参数完全相同的一批配方，训练时算一题。</summary>
public sealed record Problem(Recipe Recipe, CraftSpec Reference, int Flags, int Count)
{
    public bool Expert => Reference.Expert;
    public string Name => $"{Recipe.Id} {Reference.MaxProgress}/{Reference.Goal(Recipe)}/{Reference.MaxDurability}{(Recipe.MissionAction == 0 ? "" : " 任务技能")}";
}

/// <summary>
/// 出题：从数据里的全部配方中挑一题，配上随机装备，并时常把数值、球色概率、任务技能改一改，
/// 让网络学会看条件办事，而不是背下现有配方。题目、装备范围、技能等级都来自 data 目录，不写死。
/// </summary>
public sealed class Curriculum
{
    private readonly GameData _data;
    public GameData Data => _data;
    public int Level => _level;
    private readonly Dictionary<(int Job, int Level), (Stats Low, Stats High)> _gear = [];
    private readonly int _level;
    private readonly Dictionary<int, IReadOnlyList<GearSet>> _sets = [];
    public Problem[] Train { get; }
    public Problem[] Exam { get; }
    public double[] Weights { get; }

    /// <summary>有多少局改动题目的数值</summary>
    public double Altered = 0.35;
    /// <summary>高难占多少局：题少但难，值得多练</summary>
    public double ExpertShare = 0.5;
    /// <summary>有多少局不许用某些技能</summary>
    public double BanShare = 0.3;
    /// <summary>各技能在多少比例的局里用得上，由训练时的对局统计；越常用的越常禁，因为少了它打法变得最多</summary>
    public double[] Usage = [.. Enumerable.Repeat(0.5, ActionInfo.Count + 1)];
    private const double RarelyUsed = 0.1;
    private readonly int _experts;

    public Curriculum(GameData data, int level, IReadOnlySet<int> heldOutFlags, bool normal = true)
    {
        (_data, _level) = (data, level);
        foreach (var job in data.Recipes.Values.Select(r => r.Job).Distinct())
        {
            // 下限：最差一套不吃食药；上限：最好一套带食药和专家
            var sets = _sets[job] = GearSet.Load(data, job);
            var bare = sets.Select(g => g.ToCrafter(buffs: false).Total).ToArray();
            var full = sets.Select(g => g.ToCrafter(specialist: true).Total).ToArray();
            _gear[(job, level)] = (new(bare.Min(s => s.Craftsmanship), bare.Min(s => s.Control), bare.Min(s => s.CP)), new(full.Max(s => s.Craftsmanship), full.Max(s => s.Control), full.Max(s => s.CP)));
        }
        var all = data.Recipes.Values.OrderBy(r => r.Id).Select(r => (Recipe: r, Spec: Create(r, level, "high", false))).Where(x => normal || x.Spec.Expert)
            .GroupBy(x => (x.Spec.Expert, x.Recipe.MaxAdjustLevel, x.Spec.MaxProgress, x.Spec.MaxQuality, x.Spec.MaxDurability, Goal: x.Spec.Goal(x.Recipe), x.Spec.Tiers, x.Spec.BaseProgress, x.Spec.BaseQuality,
                Odds: string.Join(',', x.Spec.ConditionOdds), x.Spec.MaterialMiracleCharges, x.Spec.SteadyHandCharges, x.Recipe.RequiredCraftsmanship, x.Recipe.RequiredControl))
            .Select(g => new Problem(g.First().Recipe, g.First().Spec, data.LevelRow(g.First().Recipe, level).Conditions, g.Count())).OrderByDescending(p => p.Expert).ToArray();
        foreach (var job in _sets.Keys)
            for (var l = 1; l < level; l++) _gear[(job, l)] = LevelGear.Range(data, job, l);
        Exam = [.. all.Where(p => heldOutFlags.Contains(p.Flags))];
        Train = [.. all.Where(p => !heldOutFlags.Contains(p.Flags))];
        _experts = Train.Count(p => p.Expert);
        Weights = [.. Train.Select(_ => 1.0)];
    }

    /// <summary>一个配方全部要紧的参数，不看装备；用来认出更新后才有的题。</summary>
    public static string KeyOf(GameData data, Recipe r)
    {
        var l = data.RecipeLevels.First(x => x.Id == r.RecipeLevel);
        return string.Join('/', l with { Id = 0 }, r.MaxAdjustLevel, r.DifficultyFactor, r.QualityFactor, r.DurabilityFactor, r.RequiredQuality, r.RequiredCraftsmanship, r.RequiredControl, r.ExpertFlag, r.Collectable, r.TiersArePercent, r.Tiers, r.MissionAction, r.MissionCharges);
    }

    /// <summary>随人物等级变化的配方（宇宙探索）从这一级开始练</summary>
    private const int ScaledFrom = 10;
    /// <summary>普通配方的三维下限取低这么多级的装备</summary>
    private const int OldestGear = 20;

    private int LevelOf(Problem p) => _data.LevelRow(p.Recipe, _level).Level;
    private int LowestLevel(Problem p) => p.Recipe.MaxAdjustLevel > 0 ? ScaledFrom : LevelOf(p);

    /// <summary>某个等级出题和考试用的总三维，供人核对。</summary>
    public (Stats Low, Stats Normal, Stats Expert, Stats High) StatsAt(int job, int level)
    {
        var (low, high) = LevelGear.Range(_data, job, level);
        return (low, Between(low, high, NormalGear), Between(low, high, ExpertGear), high);
    }

    // 考试时的装备在当级最差（0）与最好（100）之间的位置：练级的人装备一般，做高难的人会备齐
    private const int NormalGear = 50, ExpertGear = 90;
    private static Stats Between(Stats a, Stats b, int percent) => a + new Stats((b.Craftsmanship - a.Craftsmanship) * percent / 100, (b.Control - a.Control) * percent / 100, (b.CP - a.CP) * percent / 100);

    /// <summary>用配方当年等级、当年的装备做：考练级时够不够用。配方本来就是满级的返回 null。</summary>
    /// <param name="raw">不把最高目标当成必须达到的品质，用来按奖励算分</param>
    public CraftSpec? AtOwnLevel(Problem p, bool raw = false)
    {
        // 随等级变化的配方没有固定等级，按编号把各题摊到不同等级上
        var level = p.Recipe.MaxAdjustLevel > 0 ? ScaledFrom + p.Recipe.Id * 37 % (_level - ScaledFrom) : LevelOf(p);
        if (level >= _level) return null;
        var (low, high) = _gear[(p.Recipe.Job, level)];
        var gear = Between(low, high, p.Expert ? ExpertGear : NormalGear);
        var s = CraftFactory.Create(_data, p.Recipe, new Crafter { Level = level, Gear = new(Math.Max(p.Recipe.RequiredCraftsmanship, gear.Craftsmanship), Math.Max(p.Recipe.RequiredControl, gear.Control), gear.CP) });
        return raw ? s : s.With(goal: s.Goal(p.Recipe));
    }

    public CraftSpec Create(Recipe r, int level, string preset, bool specialist, bool raw = false)
    {
        var s = CraftFactory.Create(_data, r, _sets[r.Job].First(g => g.Id == preset).For(_data, r).ToCrafter(specialist: specialist) with { Level = level });
        return raw ? s : s.With(goal: s.Goal(r));
    }

    /// <summary>挑几个技能不许用：四次里有一次是全部靠运气的技能（界面上有这个按钮），其余随机 1～3 个。</summary>
    public ulong Ban(CraftSpec s, ref Rng rng)
    {
        ulong banned = 0;
        if (rng.Next(4) == 0)
        {
            foreach (ref readonly var a in ActionInfo.All) if (a.SuccessPercent < 100) banned |= 1UL << (int)a.Action;
            return banned;
        }
        Span<double> w = stackalloc double[Usage.Length];
        for (var i = 0; i < w.Length; i++) w[i] = s.Knows((CraftAction)i) ? RarelyUsed + Usage[i] : 0;
        for (var n = 1 + rng.Next(3); n > 0; n--)
        {
            var i = Pick(w, rng.NextDouble());
            banned |= 1UL << i;
            w[i] = 0;
        }
        return banned;
    }

    /// <summary>出一题。</summary>
    public CraftSpec Draw(ref Rng rng)
    {
        var expert = _experts == Train.Length || _experts > 0 && rng.NextDouble() < ExpertShare;
        var p = expert ? Train[Pick(Weights.AsSpan(0, _experts), rng.NextDouble())] : Train[_experts + Pick(Weights.AsSpan(_experts), rng.NextDouble())];
        var r = p.Recipe;
        // 高难一半用满级人物做；普通配方满级后太简单，一半用刚好够级的人物做；其余在两者之间
        var (own, dice, scaled) = (LowestLevel(p), rng.Next(4), r.MaxAdjustLevel > 0);
        // 制作笔记按五级一段开放，段内能做比自己高几级的
        if (own < _level) own -= rng.Next((own - 1) % 5 + 1);
        var between = own >= _level ? _level : own + rng.Next(_level - own);
        var level = own >= _level ? _level : dice switch { 0 => _level, 1 => between, 2 => expert ? _level : scaled ? between : own, _ => scaled ? between : own };
        var (low, high) = _gear[(r.Job, level)];
        if (!expert) low = _gear[(r.Job, Math.Max(1, level - OldestGear))].Low; // 练级的人装备常跟不上等级
        // 三维大体同进退，再各自浮动
        var t = rng.NextDouble();
        // 上限再放宽一截：以后的新装备仍落在练过的范围里
        double At(ref Rng rng) => Math.Clamp(t * 1.15 + (rng.NextDouble() - 0.5) * 0.5, 0, 1.3);
        var stats = new Stats(
            Math.Max(r.RequiredCraftsmanship, (int)(low.Craftsmanship + (high.Craftsmanship - low.Craftsmanship) * At(ref rng))),
            Math.Max(r.RequiredControl, (int)(low.Control + (high.Control - low.Control) * At(ref rng))),
            (int)(low.CP + (high.CP - low.CP) * At(ref rng)));
        var specialist = r.SpecialistOnly || level >= ActionInfo.Of(CraftAction.CarefulObservation).Level && rng.NextDouble() < 0.4;
        var s = CraftFactory.Create(_data, r, new Crafter { Level = level, Gear = specialist ? new(stats.Craftsmanship - 20, stats.Control - 20, stats.CP - 15) : stats, Specialist = specialist, EnhancedGood = level >= 90 && rng.Next(3) == 0, ManipulationUnlocked = rng.Next(20) != 0 });

        var goal = s.Goal(r);
        // 有档位的也练别的目标：够不到最高档时要会退一步，想要满品质时也要会
        if (s.Tiers.Mid > 0 && r.RequiredQuality == 0 && rng.Next(4) == 0) goal = rng.Next(3) switch { 0 => s.MaxQuality, 1 => s.Tiers.Mid, _ => Math.Max(s.Tiers.Low, 1) };
        // 只看 HQ 率的：装备差时够不到满品质，要会尽量往高做
        if (r.CanHq && !r.Collectable && r.RequiredQuality == 0 && rng.Next(3) == 0) goal = (int)(goal * rng.NextDouble());
        var odds = s.ConditionOdds;
        int? progress = null, quality = null, durability = null, miracles = null, steady = null;
        if (rng.NextDouble() < Altered)
        {
            // 上浮多于下调：给以后版本更难的配方留余地
            progress = (int)(s.MaxProgress * (0.75 + 0.6 * rng.NextDouble()));
            var q = 0.75 + 0.6 * rng.NextDouble();
            goal = (int)(goal * q);
            quality = Math.Max(goal, (int)(s.MaxQuality * q));
            durability = 5 * (4 + rng.Next(13));
            if (expert) odds = Train[rng.Next(_experts)].Reference.ConditionOdds;
            var mission = rng.Next(expert ? 4 : 12);
            miracles = mission == 0 ? 1 + rng.Next(4) : 0;
            steady = mission == 1 ? 1 + rng.Next(4) : 0;
        }
        // 普通配方的高品质概率各家说法不一（12%～25%），练习时整段都覆盖
        if (!s.Expert && odds[(int)Condition.Good] is > 0 and < 1)
        {
            double good = 0.08 + 0.22 * rng.NextDouble(), excellent = 0.01 + 0.04 * rng.NextDouble();
            odds = new double[odds.Length];
            (odds[0], odds[(int)Condition.Good], odds[(int)Condition.Excellent]) = (1 - good - excellent, good, excellent);
        }
        // 球色概率本来就是估计值，练习时每种各自浮动
        var jittered = new double[odds.Length];
        var sum = 0.0;
        for (var i = 0; i < odds.Length; i++) sum += jittered[i] = odds[i] * (0.75 + 0.5 * rng.NextDouble());
        for (var i = 0; i < odds.Length; i++) jittered[i] /= sum;
        var made = s.With(jittered, goal: goal, maxProgress: progress, maxQuality: quality, maxDurability: durability, miracles: miracles, steadyHands: steady);
        return rng.NextDouble() < BanShare ? made.With(banned: Ban(made, ref rng)) : made;
    }

    public static int Pick(ReadOnlySpan<double> weights, double roll)
    {
        var sum = 0.0;
        foreach (var w in weights) sum += w;
        roll *= sum;
        var last = 0;
        for (var i = 0; i < weights.Length; i++)
            if (weights[i] > 0) { last = i; if ((roll -= weights[i]) < 0) break; }
        return last;
    }
}
