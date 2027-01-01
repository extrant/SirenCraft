using System.Runtime.CompilerServices;

namespace SirenCraft.Core;

[Flags]
public enum ActionTraits : ushort
{
    None = 0,
    Progress = 1,
    Quality = 2,
    /// <summary>不消耗作业次数：不推进增益，不触发掌握</summary>
    Free = 4,
    Specialist = 8,
    Mission = 16,
    /// <summary>有"起手 + 收尾"两段动画的长动作；其余（多为增益）只有收尾一段。与客户端技能表的动画栏一致</summary>
    Long = 32,
}

/// <summary>
/// 技能的静态信息。代码里只写编号、动作长短和归属，数值全部来自 data 里的 actions.tsv 和 action_effects.tsv（由客户端的技能说明导出，编译时打包进来）。
/// 效果随等级变的查 <see cref="ProgressAt"/>、<see cref="QualityAt"/>、<see cref="TurnsAt"/>。
/// </summary>
public readonly record struct ActionInfo(CraftAction Action, uint GameId, ActionTraits Traits)
{
    public string Name { get; private init; } = "";
    /// <summary>几级学会。这个版本里没有的技能是 255，谁都用不了。</summary>
    public byte Level { get; private init; } = 255;
    public short CP { get; private init; }
    public byte Durability { get; private init; }
    public byte SuccessPercent { get; private init; } = 100;
    /// <summary>接在连击后面时的制作力，没有连击的和 <see cref="CP"/> 相同</summary>
    public short ComboCP { get; private init; }
    /// <summary>增益的幅度，百分比</summary>
    public short Percent { get; private init; }
    /// <summary>一次制作最多用几次，不限的为 0</summary>
    public byte Uses { get; private init; }
    /// <summary>恢复多少耐久，全部恢复的是 <see cref="Full"/></summary>
    public short RestoreDurability { get; private init; }
    public short RestoreCP { get; private init; }
    /// <summary>内静在每次加 1 之外多加几档；接在连击后面时再多加几档</summary>
    public byte InnerQuiet { get; private init; }
    public byte ComboInnerQuiet { get; private init; }
    /// <summary>每档内静让效率提高多少，以及效率的上限</summary>
    public short PerInnerQuiet { get; private init; }
    public short MaxEfficiency { get; private init; }
    /// <summary>按时间算的效果持续多少毫秒</summary>
    public int LastsMs { get; private init; }

    public const short Full = short.MaxValue;

    public bool Has(ActionTraits t) => (Traits & t) != 0;

    /// <summary>按下后要多久才能按下一个技能（秒，不含网络延迟）。社区常用值，待用实机记录校准。</summary>
    public float Seconds => Has(ActionTraits.Long) ? 2.5f : 1.25f;

    /// <summary>编入宏时需要的等待秒数。</summary>
    public int MacroWait => Has(ActionTraits.Long) ? 3 : 2;

    private const ActionTraits L = ActionTraits.Long, F = ActionTraits.Free, S = ActionTraits.Specialist, M = ActionTraits.Mission;

    // 编号为刻木匠版本。任务技能占不占作业次数，说明里没写，所以写在这里
    private static readonly ActionInfo[] Known =
    [
        new(CraftAction.BasicSynthesis, 100001, L),
        new(CraftAction.CarefulSynthesis, 100203, L),
        new(CraftAction.RapidSynthesis, 100363, L),
        new(CraftAction.Groundwork, 100403, L),
        new(CraftAction.IntensiveSynthesis, 100315, L),
        new(CraftAction.PrudentSynthesis, 100427, L),
        new(CraftAction.MuscleMemory, 100379, L),
        new(CraftAction.BasicTouch, 100002, L),
        new(CraftAction.StandardTouch, 100004, L),
        new(CraftAction.AdvancedTouch, 100411, L),
        new(CraftAction.HastyTouch, 100355, L),
        new(CraftAction.DaringTouch, 100451, L),
        new(CraftAction.PreparatoryTouch, 100299, L),
        new(CraftAction.PreciseTouch, 100128, L),
        new(CraftAction.PrudentTouch, 100227, L),
        new(CraftAction.TrainedFinesse, 100435, L),
        new(CraftAction.RefinedTouch, 100443, L),
        new(CraftAction.Reflect, 100387, L),
        new(CraftAction.ByregotsBlessing, 100339, L),
        new(CraftAction.TrainedEye, 100283, L),
        new(CraftAction.DelicateSynthesis, 100323, L),
        new(CraftAction.Veneration, 19297, ActionTraits.None),
        new(CraftAction.Innovation, 19004, ActionTraits.None),
        new(CraftAction.GreatStrides, 260, ActionTraits.None),
        new(CraftAction.WasteNot, 4631, ActionTraits.None),
        new(CraftAction.WasteNot2, 4639, ActionTraits.None),
        new(CraftAction.Manipulation, 4574, ActionTraits.None),
        new(CraftAction.MastersMend, 100003, L),
        new(CraftAction.ImmaculateMend, 100467, L),
        new(CraftAction.TricksOfTheTrade, 100371, L),
        new(CraftAction.Observe, 100010, L),
        new(CraftAction.FinalAppraisal, 19012, ActionTraits.None),
        new(CraftAction.TrainedPerfection, 100475, L),
        new(CraftAction.CarefulObservation, 100395, S | L),
        new(CraftAction.HeartAndSoul, 100419, S | L),
        new(CraftAction.QuickInnovation, 100459, S | L),
        new(CraftAction.MaterialMiracle, 41269, F | M),
        new(CraftAction.SteadyHand, 46843, M)
    ];

    private const int Levels = 256;
    /// <summary>一共认识多少种技能，含这个版本里已经没有的</summary>
    public static readonly int Count = Known.Length;
    private static readonly int Stride = Count + 1;
    private static readonly short[] Progresses = new short[Levels * Stride], Qualities = new short[Levels * Stride];
    private static readonly byte[] Turns = new byte[Levels * Stride];
    private static readonly ActionInfo[] Table = Build();
    private static readonly ActionInfo[] Present = [.. Table.Where(a => a.Exists)];
    /// <summary>这个版本里已经没有的技能，第 n 位对应编号为 n 的 <see cref="CraftAction"/></summary>
    public static readonly ulong Missing = Known.Where(a => !Table[(int)a.Action].Exists).Aggregate(0UL, (m, a) => m | 1UL << (int)a.Action);
    public bool Exists => Action != CraftAction.None && Level != 255;

    /// <summary>这一级时的制作效率、加工效率，不加进展或品质的为 0；直接加满的是 <see cref="Full"/>。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ProgressAt(int level, CraftAction a) => Progresses[(level & 255) * Stride + (int)a];
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int QualityAt(int level, CraftAction a) => Qualities[(level & 255) * Stride + (int)a];
    /// <summary>这一级时用一次，效果持续几次作业。</summary>
    public static byte TurnsAt(int level, CraftAction a) => Turns[(level & 255) * Stride + (int)a];
    /// <summary>满级时持续几次作业</summary>
    public static byte TurnsOf(CraftAction a) => TurnsAt(Levels - 1, a);

    private static ActionInfo[] Build()
    {
        var actions = Resources.Table("actions.tsv").ToDictionary(r => uint.Parse(r["id"]));
        var effects = Resources.Table("action_effects.tsv").GroupBy(r => uint.Parse(r["id"])).ToDictionary(g => g.Key, g => g.OrderBy(r => int.Parse(r["level"])).ToArray());
        var table = new ActionInfo[Known.Length + 1];
        table[0] = new(CraftAction.None, 0, ActionTraits.None) { Name = "无", Level = 0 };
        for (var i = 1; i < table.Length; i++)
        {
            var a = table[i] = Known[i - 1];
            if ((int)a.Action != i) throw new InvalidOperationException($"技能表顺序错误: {a.Action}");
            if (!actions.TryGetValue(a.GameId, out var row) || !effects.TryGetValue(a.GameId, out var parts)) { table[i] = a with { Name = a.Action.ToString(), Level = 255 }; continue; }
            var r = parts[0];
            short Number(string key) => r[key] is var x && x == "" ? (short)0 : x == "max" ? Full : short.Parse(x);
            var cp = short.Parse(row["cp"]);
            var traits = a.Traits | (r["progress"] != "" ? ActionTraits.Progress : 0) | (r["quality"] != "" ? ActionTraits.Quality : 0) | (r["free"] == "1" ? F : 0);
            table[i] = new(a.Action, a.GameId, traits)
            {
                Name = row["name"], Level = byte.Parse(row["level"]), CP = cp, Durability = (byte)Number("durability"), SuccessPercent = r["success"] == "" ? (byte)100 : (byte)Number("success"),
                ComboCP = r["combo_cp"] == "" ? cp : Number("combo_cp"), Percent = Number("percent"), Uses = (byte)Number("uses"), RestoreDurability = Number("restore_durability"), RestoreCP = Number("restore_cp"),
                InnerQuiet = (byte)Number("inner_quiet"), ComboInnerQuiet = (byte)Number("combo_inner_quiet"), PerInnerQuiet = Number("per_inner_quiet"), MaxEfficiency = Number("max_efficiency"),
                LastsMs = Number("seconds") * 1000,
            };
            // 还没学会的等级也填上第一段的数，查的时候不用再判断
            for (var level = 0; level < Levels; level++)
            {
                r = parts.LastOrDefault(p => int.Parse(p["level"]) <= level) ?? parts[0];
                Progresses[level * Stride + i] = Number("progress"); Qualities[level * Stride + i] = Number("quality"); Turns[level * Stride + i] = (byte)Number("turns");
            }
        }
        return table;
    }

    public static ref readonly ActionInfo Of(CraftAction a) => ref Table[(int)a];

    /// <summary>这个版本里有的全部技能，不含 <see cref="CraftAction.None"/>。</summary>
    public static ReadOnlySpan<ActionInfo> All => Present;

    public static CraftAction Parse(string s)
    {
        s = s.Trim();
        foreach (ref readonly var a in All)
            if (a.Name == s || a.Action.ToString().Equals(s, StringComparison.OrdinalIgnoreCase) || a.GameId.ToString() == s)
                return a.Action;
        throw new FormatException($"不认识的技能: {s}");
    }
}
