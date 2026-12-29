using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Services;
using SirenCraft.Core;
using SirenCraft.Solver;

namespace SirenCraft.Plugin;

/// <summary>
/// 像象棋引擎那样显示求解器在想什么：预测、走势和做过的步骤画在一条竖向时间轴上，下面是候选。只画图，不影响求解。
/// </summary>
public sealed class EnginePanel(ITextureProvider textures, IDataManager excel, GameData data)
{
    private readonly Dictionary<uint, uint?> _icons = [];

    private static float S => Journal.S;
    private static float Width => Journal.Width;
    private static uint U(Vector4 c, float alpha = 1) => Journal.C(c, alpha);

    internal static Vector4 ColorOf(Condition c)
    {
        var (day, night) = c switch
        {
            Condition.Good => (0x972838u, 0xF08A9Bu), Condition.Excellent => (0x82550Fu, 0xE5B65Au), Condition.Poor => (0x774264u, 0xC99BC0u),
            Condition.Centered => (0x8F5818u, 0xE0A869u), Condition.Sturdy => (0x265A7Au, 0x86BFE3u), Condition.Pliant => (0x235D48u, 0x7ACBA0u),
            Condition.Malleable => (0x374493u, 0xA3AEF2u), Condition.Primed => (0x693E7Fu, 0xC7A0E0u), Condition.GoodOmen => (0x9A461Cu, 0xF0A07Au),
            Condition.Robust => (0x145C60u, 0x74C6CBu), _ => (0x5A4837u, 0xB9AC98u),
        };
        return Journal.Color(Journal.Night ? night : day);
    }

    internal static string NameOf(Condition c) => c switch
    {
        Condition.Good => L.T("高品质"), Condition.Excellent => L.T("最高品质"), Condition.Poor => L.T("低品质"), Condition.Centered => L.T("安定"), Condition.Sturdy => L.T("结实"), Condition.Pliant => L.T("高效"),
        Condition.Malleable => L.T("大进展"), Condition.Primed => L.T("长持续"), Condition.GoodOmen => L.T("好兆头"), Condition.Robust => L.T("强韧"), _ => L.T("通常"),
    };

    private static string GoalOf(Recipe r) => r.RequiredQuality > 0 ? L.T("Required") : r.ScoredByQuality ? L.T("Full") : r.Collectable ? L.T("Top") : r.CanHq ? L.T("Full") : L.T("Made");

    /// <summary>在指定位置画一个技能图标。</summary>
    public void IconAt(ImDrawListPtr dl, CraftAction a, int job, Vector2 at, float size, float alpha = 1)
    {
        var id = data.ActionId(a, job);
        if (!_icons.TryGetValue(id, out var icon))
            _icons[id] = icon = id >= 100000
                ? excel.GetExcelSheet<Lumina.Excel.Sheets.CraftAction>().TryGetRow(id, out var c) ? c.Icon : null
                : excel.GetExcelSheet<Lumina.Excel.Sheets.Action>().TryGetRow(id, out var x) ? x.Icon : null;
        if (icon is { } i)
            dl.AddImage(textures.GetFromGameIcon(new GameIconLookup(i)).GetWrapOrEmpty().Handle, at, at + new Vector2(size), Vector2.Zero, Vector2.One, U(Vector4.One, alpha));
    }

    private const int Ahead = 4;
    private const float RowH = 29, NowH = 40, AxisH = 24, IconX = 33, NameX = 62;
    private static float PlotLeft => Width * .57f;
    private static float PlotRight => Width - 20 * S;

    /// <summary>
    /// 竖向时间轴：从上到下是预测的后几步、现在这一步、做过的步骤，右边的折线是每一步按下之前的达标率。
    /// </summary>
    /// <param name="live">正在进行的制作；复盘时为 null，只画做过的步骤</param>
    /// <param name="moves">做过的步骤留几行</param>
    public void Draw(Chronicle game, LiveCraft? live, int moves)
    {
        // 刻度平时从 70% 起，掉得更低再放宽；按整局取，免得滚动时跳
        var low = game.Looks.Count == 0 ? 1 : game.Looks.Values.Min(x => x.Win);
        if (live?.Advice is { Ok: true } now) low = Math.Min(low, now.Chance);
        var (from, tick) = low >= .7 ? (.7, .1) : low >= .4 ? (.4, .2) : (0, .25);
        float X(double v) => PlotLeft + (float)((Math.Clamp(v, from, 1) - from) / (1 - from)) * (PlotRight - PlotLeft);

        Journal.Rule(Width);
        var axis = ImGui.GetCursorScreenPos() - new Vector2(0, 3 * S);
        var dl = ImGui.GetWindowDrawList();
        dl.AddText(axis + new Vector2(IconX * S, 0), U(Journal.Muted), L.T("Action"));
        for (var v = from; v < 1.001; v += tick)
        {
            var label = $"{v * 100:0}%";
            dl.AddText(axis + new Vector2(X(v) - ImGui.CalcTextSize(label).X / 2, 0), U(Journal.Muted), label);
        }
        ImGui.SetCursorScreenPos(axis + new Vector2(0, AxisH * S));

        void Grid(ImDrawListPtr d, Vector2 at, float h)
        {
            for (var v = from; v < 1.001; v += tick) d.AddLine(at + new Vector2(X(v), 0), at + new Vector2(X(v), h), U(Journal.Line, v > .999 ? .5f : .16f), 1);
        }

        if (live == null)
        {
            var h = game.Steps.Count * RowH * S;
            using var thin = ImRaii.PushStyle(ImGuiStyleVar.ScrollbarSize, 10 * S);
            using var child = ImRaii.Child("##steps", new(Width, Math.Min(h, 20 * RowH * S)), false);
            if (!child) return;
            var at = ImGui.GetCursorScreenPos();
            Grid(ImGui.GetWindowDrawList(), at, h);
            Past(game, at, game.Steps.Count, X, null);
            return;
        }

        var start = ImGui.GetCursorScreenPos();
        var bar = start + new Vector2(0, Ahead * RowH * S);
        var past = bar + new Vector2(0, NowH * S);
        var height = (Ahead * RowH + NowH + moves * RowH) * S;
        Grid(dl, start, height);
        var point = Now(game, live, start, bar, X);
        ImGui.SetCursorScreenPos(past);
        Past(game, past, moves, X, point);
        ImGui.SetCursorScreenPos(start + new Vector2(0, height));
        Others(game, live);
    }

    private static float Middle(float y, float h) => y + (h - ImGui.GetTextLineHeight()) / 2;

    /// <summary>预测的几步和现在这一步，返回现在这一步在折线上的位置。</summary>
    private Vector2? Now(Chronicle game, LiveCraft live, Vector2 start, Vector2 bar, Func<double, float> x)
    {
        var dl = ImGui.GetWindowDrawList();
        var step = game.Steps.Count;
        var advice = live.Advice is { Ok: true } a ? a : null;
        // 新的一步还没分析完时，接着用之前那条线剩下的部分，画淡一些
        var (key, look) = game.Looks.LastOrDefault(p => p.Key <= step);
        if (look is { Lines: [var line, ..] })
        {
            var next = line.Actions.Skip(step - key + 1).Take(Ahead).ToArray();
            var fade = key == step ? .75f : .4f;
            for (var i = 0; i < Ahead; i++)
            {
                var at = start + new Vector2(0, (Ahead - 1 - i) * RowH * S);
                if (i < next.Length)
                {
                    var name = Journal.Fit(L.Skill(next[i]), PlotLeft - (NameX + 8) * S);
                    dl.AddText(new(at.X, Middle(at.Y, RowH * S)), U(Journal.Muted), $"{step + 2 + i}");
                    IconAt(dl, next[i], game.Recipe.Job, at + new Vector2(IconX, (RowH - 22) / 2) * S, 22 * S, fade);
                    dl.AddText(new(at.X + NameX * S, Middle(at.Y, RowH * S)), U(Journal.Muted), name);
                }
                else if (i == next.Length && line.Waits)
                    dl.AddText(new(at.X + NameX * S, Middle(at.Y, RowH * S)), U(Journal.Muted), L.T("Wait"));
            }
            ImGui.SetCursorScreenPos(start);
            ImGui.Dummy(new(Width, Ahead * RowH * S));
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(line.Length > 0 ? L.F("Forecast", line.Length, line.Quality) : L.T("Observe"));
        }

        var out_ = 13 * S;
        var end = bar + new Vector2(Width, NowH * S);
        var win = ImGui.GetWindowPos();
        dl.PushClipRect(win, win + ImGui.GetWindowSize(), false);
        dl.AddRectFilled(bar - new Vector2(out_ - 1, 0), end + new Vector2(out_ - 2, 0), U(Journal.Green, .13f));
        dl.AddLine(bar - new Vector2(out_, 0), new(end.X + out_ - 2, bar.Y), U(Journal.Line), 1.5f * S);
        dl.AddLine(new(bar.X - out_, end.Y), end + new Vector2(out_ - 2, 0), U(Journal.Line), 1.5f * S);
        dl.PopClipRect();
        var text = Middle(bar.Y, NowH * S);
        dl.AddText(new(bar.X, text), U(Journal.Ink), $"{step + 1}");
        ImGui.SetCursorScreenPos(bar);
        ImGui.Dummy(new(Width, NowH * S));
        if (ImGui.IsItemHovered())
        {
            var phase = Phases.Of(game.Done);
            ImGui.SetTooltip($"{L.T(Phases.Name(phase))} · {L.T($"Plan{(int)phase}")}\n{L.F("PhaseTip", game.Done)}");
        }
        if (advice == null)
        {
            dl.AddText(new(bar.X + NameX * S, text), U(Journal.Muted), L.T("Busy"));
            return look != null && key == step ? new(bar.X + x(look.Win), bar.Y + NowH * S / 2) : null;
        }
        IconAt(dl, advice.Action, game.Recipe.Job, bar + new Vector2(IconX - 4, (NowH - 29) / 2) * S, 29 * S);
        dl.AddText(new(bar.X + (NameX + 4) * S, text), U(Journal.Ink), Journal.Fit(L.Skill(advice.Action), PlotLeft - (NameX + 8) * S));
        var point = new Vector2(bar.X + x(advice.Chance), bar.Y + NowH * S / 2);
        for (var y = point.Y - 8 * S; y > start.Y; y -= 9 * S) dl.AddLine(new(point.X, y), new(point.X, Math.Max(start.Y, y - 5 * S)), U(Journal.Green), 1.5f * S);
        return point;
    }

    private void Past(Chronicle game, Vector2 start, int rows, Func<double, float> x, Vector2? last)
    {
        var dl = ImGui.GetWindowDrawList();
        var line = ImGui.GetTextLineHeight();
        var points = new List<(Vector2 At, bool Bad, string Label)>();
        for (var k = 0; k < Math.Min(rows, game.Steps.Count); k++)
        {
            var i = game.Steps.Count - 1 - k;
            var s = game.Steps[i];
            var at = start + new Vector2(0, k * RowH * S);
            // 这一步按下时的球色
            var c = i == 0 ? Condition.Normal : game.Steps[i - 1].Next;
            var y = Middle(at.Y, RowH * S);
            dl.AddText(new(at.X, y), U(Journal.Muted), $"{i + 1}");
            dl.AddRectFilled(at + new Vector2(24, (RowH - 22) / 2) * S, at + new Vector2(28, (RowH + 22) / 2) * S, U(ColorOf(c)));
            IconAt(dl, s.Action, game.Recipe.Job, at + new Vector2(IconX, (RowH - 22) / 2) * S, 22 * S);
            var room = PlotLeft - (NameX + 8) * S;
            var title = Journal.Fit(Title(s) + (s.Success ? "" : " " + L.T("Failed")), room);
            dl.AddText(new(at.X + NameX * S, y), U(s.Success ? Journal.Ink : Journal.Red), title);
            var used = ImGui.CalcTextSize(title).X + 8 * S;
            if (c != Condition.Normal && used + ImGui.CalcTextSize(NameOf(c)).X <= room)
                dl.AddText(new(at.X + NameX * S + used, y), U(ColorOf(c)), NameOf(c));

            var before = game.Looks.GetValueOrDefault(i);
            var after = game.Looks.GetValueOrDefault(i + 1);
            var loss = game.Losses.GetValueOrDefault(i);
            var bad = loss >= .02 || !s.Success;
            var label = loss >= .02 ? $"{L.T("Mistake")} −{loss * 100:0.#}" : !s.Success && before != null && after != null && before.Win - after.Win >= .005 ? $"−{(before.Win - after.Win) * 100:0}" : "";
            if (before != null) points.Add((new(at.X + x(before.Win), at.Y + RowH * S / 2), bad, label));

            ImGui.SetCursorScreenPos(at);
            ImGui.Dummy(new(Width, RowH * S));
            if (!ImGui.IsItemHovered()) continue;
            dl.AddRectFilled(at, at + new Vector2(Width, RowH * S), U(Journal.Green, .07f));
            var tip = $"{L.F("Step", i + 1)}  {NameOf(c)}\n{Title(s)}{(s.Success ? "" : $" ({L.T("Failed")})")}";
            if (before != null) tip += $"\n{GoalOf(game.Recipe)} {before.Win:P0}  {L.T("Made")} {before.Made:P0}";
            if (before != null && after != null) tip += $"\n{L.T("Change")} {(after.Win - before.Win) * 100:+0;-0;0}";
            if (loss >= .005) tip += "\n" + L.F("Loss", L.Skill(s.Suggested), loss * 100);
            else if (before != null && after != null) tip += "\n" + L.T("Luck");
            ImGui.SetTooltip(tip);
        }

        var prev = last;
        foreach (var (at, _, _) in points)
        {
            if (prev is { } p) dl.AddLine(p, at, U(Journal.Green), 2 * S);
            prev = at;
        }
        if (last is { } now) dl.AddCircleFilled(now, 5.5f * S, U(Journal.Green));
        foreach (var (at, bad, label) in points)
        {
            dl.AddCircleFilled(at, 4.5f * S, U(bad ? Journal.Red : Journal.Green));
            if (!bad) continue;
            dl.AddCircleFilled(at, 2.7f * S, U(Journal.Paper));
            if (label.Length == 0) continue;
            // 写在折线不经过的一侧；垫一层纸色，免得和网格线混在一起
            var w = ImGui.CalcTextSize(label).X;
            var left = at.X + 10 * S + w > start.X + Width;
            var to = new Vector2(left ? at.X - 10 * S - w : at.X + 10 * S, at.Y - line / 2);
            dl.AddRectFilled(to - new Vector2(2 * S, 0), to + new Vector2(w + 2 * S, line), U(Journal.Paper, .85f));
            dl.AddText(to, U(Journal.Red), label);
        }
    }

    /// <summary>另外两个候选，和各自往后的变化。</summary>
    private void Others(Chronicle game, LiveCraft live)
    {
        Journal.Rule(Width);
        var dl = ImGui.GetWindowDrawList();
        var at = ImGui.GetCursorScreenPos() - new Vector2(0, 4 * S);
        var lines = game.Looks.GetValueOrDefault(game.Steps.Count)?.Lines ?? [];
        var options = live.Advice is { Ok: true } a ? a.Options.Where(o => o.Action != a.Action).Take(2).ToArray() : [];
        for (var i = 0; i < 2; i++)
        {
            var y = at.Y + i * RowH * S;
            var text = Middle(y, RowH * S);
            if (i == 0) dl.AddText(new(at.X, text), U(Journal.Muted), L.T("Others"));
            if (i >= options.Length) continue;
            var o = options[i];
            var left = at.X + ImGui.CalcTextSize(L.T("Others")).X + 12 * S;
            IconAt(dl, o.Action, game.Recipe.Job, new(left, y + (RowH - 22) / 2 * S), 22 * S);
            var rate = $"{o.Chance * 100:0.#}%";
            var right = at.X + Width;
            dl.AddText(new(right - ImGui.CalcTextSize(rate).X, text), U(Journal.Ink), rate);
            left += 29 * S;
            var line = lines.FirstOrDefault(l => l.Actions is [var first, ..] && first == o.Action);
            var route = line?.Actions.Skip(1).Take(5).ToArray() ?? [];
            var begin = right - 54 * S - route.Length * 22 * S;
            dl.AddText(new(left, text), U(Journal.Ink), Journal.Fit(L.Skill(o.Action), begin - left - 6 * S));
            for (var k = 0; k < route.Length; k++) IconAt(dl, route[k], game.Recipe.Job, new(begin + k * 22 * S, y + (RowH - 19) / 2 * S), 19 * S, .85f);
            ImGui.SetCursorScreenPos(new(at.X, y));
            ImGui.Dummy(new(Width, RowH * S));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(string.Join(" → ", route.Prepend(o.Action).Select(L.Skill)) + (line == null ? "" : "\n" + (line.Length > 0 ? L.F("Forecast", line.Length, line.Quality) : L.T("Observe"))));
        }
        ImGui.SetCursorScreenPos(at + new Vector2(0, 2 * RowH * S));
        ImGui.Dummy(new(Width, 0));
    }

    /// <summary>满分、做成、做坏各多少，收藏品再列各档。</summary>
    public void ChanceTip(LiveCraft live)
    {
        var tip = L.T("Estimate");
        if (live.Game is { } game && game.Looks.GetValueOrDefault(game.Steps.Count) is { } x)
        {
            var r = game.Recipe;
            var odds = $"{GoalOf(r)} {x.Win:P0}";
            if (x.Tiers.Length >= 2) odds += $"\n{L.T("Partial")} {x.Made - x.Win:P0}";
            odds += $"\n{L.T("Failed")} {1 - x.Made:P0}";
            if (x.Tiers.Length >= 3)
            {
                var names = r.ScoredByQuality ? x.Tiers.Where((t, i) => i < 3 || i == x.Tiers.Length - 1).Select((t, i) => (L.F("Points", new[] { 100, 300, 700, 1000 }[i]), t.Chance))
            : r.Collectable ? x.Tiers.Select((t, i) => (i == 0 ? L.T("Tier1") : i == x.Tiers.Length - 1 ? L.T("Tier3") : L.T("Tier2"), t.Chance))
                    : x.Tiers.Where((t, i) => i > 0 && (x.Tiers.Length - 1 - i) % 3 == 0).Select(t => ($"{L.T("Quality")} {100.0 * t.Quality / x.Tiers[^1].Quality:0}%", t.Chance));
                odds += "\n" + L.T("Tiers") + "  " + string.Join("  ", names.Select(n => $"{n.Item1} {n.Chance:P0}"));
            }
            tip = odds + "\n" + tip;
        }
        ImGui.SetTooltip(tip);
    }

    public void StatsTip(LiveCraft live)
    {
        var (ready, total) = live.Ahead;
        ImGui.SetTooltip(live.Advice is { Ok: true } a
            ? L.F("Stats", live.Depth, a.Nodes, a.ThinkMs, live.Foreseen)
            : $"{L.T("Predict")}  {Math.Min(ready, total)} / {total}");
    }

    private static string Title(LiveStep s) => s.Action == CraftAction.None ? L.T("Unknown") : L.Skill(s.Action);
}
