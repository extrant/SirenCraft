using System.Globalization;
using Dalamud;
using Dalamud.Game;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Plugin.Services;
using SirenCraft.Core;
using SirenCraft.Solver;
using Sheets = Lumina.Excel.Sheets;

namespace SirenCraft.Plugin;

// UI-thread only. The solver, recordings and IPC retain their original identifiers and names.
internal static class L
{
    public static readonly string[] Codes = ["zh-cn", "zh-tw", "en", "ja", "ko"];
    public static readonly string[] Languages = ["简体中文", "繁體中文", "English", "日本語", "한국어"];
    private static readonly Dictionary<string, string[]> Text = [];
    private static readonly Dictionary<(string Sheet, int Id), string[]> Regional = [];
    private static readonly Dictionary<CraftAction, string[]> Skills = [];
    private static readonly Dictionary<(int Language, int Item), string> Items = [];
    private static IDataManager Excel = null!;
    public static int Language { get; private set; }
    public static void Select(int index) => Language = (uint)index < Languages.Length ? index : 0;
    public static string T(string key) => Text.TryGetValue(key, out var row) ? row[Language] : key;
    public static string F(string key, params object[] values) => string.Format(CultureInfo.InvariantCulture, T(key), values);
    public static string Skill(CraftAction action) => Skills.TryGetValue(action, out var names) ? names[Language] : T("Unknown");

    private static IEnumerable<string[]> Read(string file, char separator)
    {
        using var stream = typeof(L).Assembly.GetManifestResourceStream($"SirenCraft.Plugin.Locale.{file}")!;
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
            if (line.Length > 0) yield return line.Split(separator);
    }

    // Regional clients may omit the requested language pack.
    private static Lumina.Excel.ExcelSheet<T>? Sheet<T>(ClientLanguage lang)
        where T : struct, Lumina.Excel.IExcelRow<T>
    {
        try { return Excel.GetExcelSheet<T>(lang); }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    public static IFontHandle Init(IDataManager excel, GameData data, int language, IFontAtlas atlas)
    {
        Excel = excel;
        Select(language);
        foreach (var row in Read("UI.txt", '|')) Text.Add(row[0], row[1..]);
        foreach (var row in Read("Regional.tsv", '\t')) Regional.Add((row[0], int.Parse(row[1])), row[2..]);
        foreach (var info in ActionInfo.All)
        {
            var id = info.GameId;
            Regional.TryGetValue((id >= 100000 ? "CraftAction" : "Action", (int)id), out var region);
            var fallback = info.Name;
            string Name(ClientLanguage lang)
            {
                if (id >= 100000)
                    return Sheet<Sheets.CraftAction>(lang)?.TryGetRow(id, out var craft) == true ? craft.Name.ExtractText() : fallback;
                return Sheet<Sheets.Action>(lang)?.TryGetRow(id, out var skill) == true ? skill.Name.ExtractText() : fallback;
            }
            var english = Name(ClientLanguage.English);
            Skills[info.Action] = [info.Name, region?[0] ?? english, english, Name(ClientLanguage.Japanese), region?[1] ?? english];
        }

        // Load only glyphs actually used, including Korean even on non-Korean clients.
        var glyphs = new SortedSet<char>(string.Concat(Languages) + "−→…");
        foreach (var row in Text.Values.Concat(Regional.Values).Concat(Skills.Values))
            foreach (var name in row) glyphs.UnionWith(name);
        var ja = Sheet<Sheets.Item>(ClientLanguage.Japanese);
        foreach (var recipe in data.Recipes.Values)
        {
            glyphs.UnionWith(recipe.Name);
            if (ja?.TryGetRow((uint)recipe.Item, out var item) == true) glyphs.UnionWith(item.Name.ExtractText());
        }
        var ranges = new List<ushort> { 32, 255 };
        foreach (var c in glyphs)
        {
            if (c <= 255 || char.IsSurrogate(c)) continue;
            if (c <= ranges[^1] + 2) ranges[^1] = c;
            else { ranges.Add(c); ranges.Add(c); }
        }
        ranges.Add(0);
        Journal.Display = atlas.NewDelegateFontHandle(t => t.OnPreBuild(pre =>
        {
            pre.Font = pre.AddDalamudAssetFont(DalamudAsset.NotoSansCjkMedium,
                new SafeFontConfig { SizePx = Journal.DisplaySize, GlyphRanges = ranges.ToArray() });
        }));
        return atlas.NewDelegateFontHandle(t => t.OnPreBuild(pre =>
        {
            pre.Font = pre.AddDalamudAssetFont(DalamudAsset.NotoSansCjkRegular,
                new SafeFontConfig { SizePx = 17, GlyphRanges = ranges.ToArray() });
        }));
    }

    public static string Item(Recipe recipe)
    {
        if (Language == 0) return recipe.Name;
        var id = recipe.Item;
        if (Language is 1 or 4 && Regional.TryGetValue(("Item", id), out var names))
            return names[Language == 1 ? 0 : 1];
        if (Items.TryGetValue((Language, id), out var name)) return name;
        var sheet = Sheet<Sheets.Item>(Language == 3 ? ClientLanguage.Japanese : ClientLanguage.English);
        return Items[(Language, id)] = sheet?.TryGetRow((uint)id, out var row) == true ? row.Name.ExtractText() : recipe.Name;
    }

    public static string? MissionOf(MissionPlan? plan, in CraftState state)
    {
        if (plan == null) return null;
        var parts = new List<string>();
        if (plan.Total > 1) parts.Add(F("Piece", plan.Number, plan.Total));
        else if (plan.Mission.Crafts.Length > 1) parts.Add(T("Mission"));
        var steady = state.SteadyHandLeft > 0;
        var left = steady ? state.SteadyHandLeft : state.MaterialMiracleLeft;
        if (left > 0) parts.Add(F("Charges", Skill(steady ? CraftAction.SteadyHand : CraftAction.MaterialMiracle), left));
        if (Math.Min(left, plan.Reserved) is > 0 and var kept) parts.Add(F("Reserved", kept));
        if (plan is { Score: { } score, Mission.Gold: > 0 and var gold }) parts.Add(F("Gold", gold, score));
        return parts.Count == 0 ? null : string.Join("  ", parts);
    }

    public static string Message(string? message)
    {
        if (string.IsNullOrEmpty(message)) return T("Error");
        if (Language == 0 || Text.ContainsKey(message)) return T(message);
        if (message.StartsWith("没有配方") || message.StartsWith("没有制作状态组合")) return T("Missing");
        foreach (var info in ActionInfo.All)
        {
            if (!message.Contains($"“{info.Name}”")) continue;
            if (message.StartsWith("按了")) return F("Retry", message.Split(' ')[1], Skill(info.Action));
            return F("Blocked", Skill(info.Action));
        }
        return T("Error");
    }
}
