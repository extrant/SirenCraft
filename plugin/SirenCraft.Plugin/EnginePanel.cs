using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Services;
using SirenCraft.Core;
using SirenCraft.Solver;

namespace SirenCraft.Plugin;

/// <summary>
/// 像象棋引擎那样显示求解器在想什么：把握条、候选变化、走势图、着法列表。只画图，不影响求解。
/// </summary>
public sealed class EnginePanel(ITextureProvider textures, IDataManager excel, GameData data)
{
    private static readonly Vector4 Win = Rgb(0x4CAF6E), Made = Rgb(0xD9B44A), Fail = Rgb(0xB8504A), Back = new(1, 1, 1, 0.08f), Grid = new(1, 1, 1, 0.14f), Faint = new(1, 1, 1, 0.55f), Text = new(1, 1, 1, 0.95f), Good = Rgb(0x7FD89A), Bad = Rgb(0xF08A7E), Dark = new(0.06f, 0.07f, 0.08f, 1);
    private static readonly Vector4[] PhaseColors = [Rgb(0x5FA8E8), Rgb(0x9B8CF0), Rgb(0xF0A25C)];
    private readonly Dictionary<uint, uint?> _icons = [];

    private static float Scale => ImGuiHelpers.GlobalScale;
    private static float Width => (L.Language == 2 ? 510 : 440) * Scale;
    private static Vector4 Rgb(uint x) => new((x >> 16 & 255) / 255f, (x >> 8 & 255) / 255f, (x & 255) / 255f, 1);
    private static uint U(Vector4 c) => ImGui.GetColorU32(c);
    private static uint U(Vector4 c, float alpha) => ImGui.GetColorU32(c with { W = alpha });

    private static Vector4 ColorOf(Condition c) => Rgb(Labels.ColorOf(c));
    internal static string NameOf(Condition c) => L.T(Labels.NameOf(c));

    private static string GoalOf(Recipe r) => r.RequiredQuality > 0 ? L.T("Required") : r.ScoredByQuality ? L.T("Full") : r.Collectable ? L.T("Top") : r.CanHq ? L.T("Full") : L.T("Made");

    /// <summary>画出一个技能图标占的位置，鼠标停上去显示名字。</summary>
    public void Icon(CraftAction a, int job, float size, bool framed = false)
    {
        var id = data.ActionId(a, job);
        if (!_icons.TryGetValue(id, out var icon))
            _icons[id] = icon = id >= 100000
                ? excel.GetExcelSheet<Lumina.Excel.Sheets.CraftAction>().TryGetRow(id, out var c) ? c.Icon : null
                : excel.GetExcelSheet<Lumina.Excel.Sheets.Action>().TryGetRow(id, out var x) ? x.Icon : null;
        if (icon is { } i) ImGui.Image(textures.GetFromGameIcon(new GameIconLookup(i)).GetWrapOrEmpty().Handle, new(size, size)); else ImGui.Dummy(new(size, size));
        if (framed) ImGui.GetWindowDrawList().AddRect(ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), U(Win), 3 * Scale, ImDrawFlags.None, 2 * Scale);
        if (a != CraftAction.None && ImGui.IsItemHovered()) ImGui.SetTooltip(L.Skill(a));
    }

    /// <param name="live">正在进行的制作；复盘时为 null</param>
    /// <param name="moves">着法列表显示最近几步</param>
    public void Draw(Chronicle game, LiveCraft? live, int moves)
    {
        var at = game.Steps.Count;
        Insight? now = null;
        // 新的一步还没分析完时，先留着上一步的
        foreach (var (i, x) in game.Looks) if (i <= at) now = x;
        if (now != null && live != null && !Simulator.IsFinished(game.Spec, live.State))
        {
            Progress(game, live);
            Odds(game.Recipe, now);
            Lines(game.Recipe, now);
        }
        if (game.Looks.Count > 0) Graph(game, live != null ? now : null);
        Moves(game, moves);
        if (live != null) Thinking(live);
    }

    /// <summary>前期、中期、后期三段进度，下面说明这一段的打算和现在这一下是为了什么。</summary>
    private static void Progress(Chronicle game, LiveCraft live)
    {
        var phase = Phases.Of(game.Done);
        var (at, draw, gap, h) = (ImGui.GetCursorScreenPos(), ImGui.GetWindowDrawList(), 3 * Scale, 20 * Scale);
        var w = (Width - 2 * gap) / 3;
        for (var i = 0; i < 3; i++)
        {
            var from = new Vector2(at.X + i * (w + gap), at.Y);
            var fill = (float)Math.Clamp(game.Done * 3 - i, 0, 1);
            draw.AddRectFilled(from, from + new Vector2(w, h), U(Back), 3 * Scale);
            if (fill > 0) draw.AddRectFilled(from, from + new Vector2(w * fill, h), U(PhaseColors[i], (int)phase == i ? 1 : 0.55f), 3 * Scale);
            if ((int)phase == i) draw.AddRect(from, from + new Vector2(w, h), U(PhaseColors[i]), 3 * Scale, ImDrawFlags.None, 1.5f * Scale);
            var name = L.T(Phases.Name((Phase)i));
            var t = ImGui.CalcTextSize(name);
            var text = from + new Vector2((w - t.X) / 2, (h - t.Y) / 2);
            // 填色盖过一半文字时用深色字，否则用浅色字
            draw.AddText(text, U(w * fill > (w + t.X) / 2 ? Dark : (int)phase == i ? Text : Faint), name);
        }
        ImGui.Dummy(new(Width, h));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(string.Join("\n", Enum.GetValues<Phase>().Select(p => $"{L.T(Phases.Name(p))} · {L.T($"Plan{(int)p}")}")) + "\n\n" + L.F("PhaseTip", game.Done));
        ImGui.TextColored(PhaseColors[(int)phase], L.T(Phases.Name(phase)));
        ImGui.SameLine();
        ImGui.PushTextWrapPos(Width);
        ImGui.TextUnformatted(L.T($"Plan{(int)phase}"));
        ImGui.PopTextWrapPos();
        ImGui.TextDisabled(live.Advice is { Ok: true } a ? L.T(Phases.PurposeOf(a.Action)) : L.T("Waiting"));
    }

    /// <summary>满分、做成、做坏三段，相当于引擎的胜、和、负。</summary>
    private static void Odds(Recipe r, Insight x)
    {
        var (win, made) = (x.Win, x.Made);
        var single = x.Tiers.Length < 2;
        var (at, size, draw) = (ImGui.GetCursorScreenPos(), new Vector2(Width, 20 * Scale), ImGui.GetWindowDrawList());
        var left = at.X;
        void Part(double share, Vector4 color)
        {
            var w = size.X * (float)share;
            if (w < 0.5f) return;
            draw.AddRectFilled(new(left, at.Y), new(left + w, at.Y + size.Y), U(color));
            var label = $"{share * 100:0}%";
            var t = ImGui.CalcTextSize(label);
            if (t.X + 6 * Scale < w) draw.AddText(new(left + (w - t.X) / 2, at.Y + (size.Y - t.Y) / 2), U(Dark), label);
            left += w;
        }
        Part(win, Win);
        Part(made - win, Made);
        Part(1 - made, Fail);
        ImGui.Dummy(size);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("Estimate"));
        Legend(Win, $"{GoalOf(r)} {win:P0}");
        if (!single) { ImGui.SameLine(); Legend(Made, $"{L.T("Partial")} {made - win:P0}"); }
        ImGui.SameLine();
        Legend(Fail, $"{L.T("Failed")} {1 - made:P0}");

        // 收藏品的三档，或只求 HQ 时的几个品质
        if (x.Tiers.Length < 3) return;
        var names = r.ScoredByQuality ? x.Tiers.Where((t, i) => i < 3 || i == x.Tiers.Length - 1).Select((t, i) => (L.F("Points", new[] { 100, 300, 700, 1000 }[i]), t.Chance))
            : r.Collectable ? x.Tiers.Select((t, i) => (i == 0 ? L.T("Tier1") : i == x.Tiers.Length - 1 ? L.T("Tier3") : L.T("Tier2"), t.Chance))
            : x.Tiers.Where((t, i) => i > 0 && (x.Tiers.Length - 1 - i) % 3 == 0).Select(t => ($"{L.T("Quality")} {100.0 * t.Quality / x.Tiers[^1].Quality:0}%", t.Chance));
        ImGui.TextDisabled(L.T("Tiers") + "  " + string.Join("  ", names.Select(n => $"{n.Item1} {n.Chance:P0}")));
    }

    private static void Legend(Vector4 color, string text)
    {
        var (at, h) = (ImGui.GetCursorScreenPos(), ImGui.GetTextLineHeight());
        ImGui.GetWindowDrawList().AddRectFilled(at + new Vector2(0, h * 0.25f), at + new Vector2(h * 0.5f, h * 0.75f), U(color), 2 * Scale);
        ImGui.Dummy(new(h * 0.6f, h));
        ImGui.SameLine(0, 2 * Scale);
        ImGui.TextUnformatted(text);
    }

    /// <summary>几个候选技能，和各自往后的变化。</summary>
    private void Lines(Recipe r, Insight x)
    {
        ImGui.Spacing();
        var size = 24 * Scale;
        for (var i = 0; i < x.Lines.Length; i++)
        {
            var line = x.Lines[i];
            using var _ = ImRaii.PushStyle(ImGuiStyleVar.Alpha, 0.6f, i > 0);
            var at = ImGui.GetCursorPos();
            ImGui.SetCursorPosY(at.Y + (size - ImGui.GetTextLineHeight()) / 2);
            ImGui.TextColored(i == 0 ? Good : Text, $"{line.Chance:P0}");
            ImGui.SetCursorPos(at + new Vector2(46 * Scale, 0));
            var tail = line.Length > 0 ? L.F("Steps", line.Length) : line.Waits ? L.T("Wait") : "…";
            var tailWidth = Math.Max(54 * Scale, ImGui.CalcTextSize(tail).X + 6 * Scale);
            var room = (int)((Width - 46 * Scale - tailWidth) / (size + 3 * Scale));
            for (var k = 0; k < Math.Min(room, line.Actions.Length); k++)
            {
                if (k > 0) ImGui.SameLine(0, 3 * Scale);
                Icon(line.Actions[k], r.Job, size, i == 0 && k == 0);
            }
            ImGui.SetCursorPos(at + new Vector2(Width - tailWidth, (size - ImGui.GetTextLineHeight()) / 2));
            ImGui.TextDisabled(tail);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(line.Length > 0 ? L.F("Forecast", line.Length, line.Quality) : L.T("Observe"));
            ImGui.SetCursorPos(at + new Vector2(0, size + 3 * Scale));
        }
    }

    /// <summary>把握随步数的走势，底下一排是每步的球色。</summary>
    private void Graph(Chronicle game, Insight? now)
    {
        ImGui.Spacing();
        var (at, size, draw) = (ImGui.GetCursorScreenPos(), new Vector2(Width, 74 * Scale), ImGui.GetWindowDrawList());
        var strip = 9 * Scale;
        var bottom = at.Y + size.Y - strip;
        var steps = game.Steps.Count;
        // 横轴留出预计还要走的步数，能看出做到哪了；每步平均约 1.7 秒
        var span = Math.Max(1, steps + (now is { Lines: [var next, ..] } ? Math.Max(1, (int)Math.Round(next.Length > 0 ? next.Length : next.Seconds / 1.7)) : 0));
        float X(int i) => at.X + size.X * i / span;
        float Y(double v) => bottom - (float)Math.Clamp(v, 0, 1) * (bottom - at.Y - 2 * Scale);
        draw.AddRectFilled(at, new(at.X + size.X, bottom), U(Back), 3 * Scale);
        draw.AddLine(new(at.X, Y(0.5)), new(at.X + size.X, Y(0.5)), U(Grid), 1);

        var looks = game.Looks.ToArray();
        for (var k = 1; k < looks.Length; k++)
        {
            var ((i, a), (j, b)) = ((looks[k - 1].Key, looks[k - 1].Value), (looks[k].Key, looks[k].Value));
            draw.AddQuadFilled(new(X(i), Y(a.Win)), new(X(j), Y(b.Win)), new(X(j), bottom), new(X(i), bottom), U(Win, 0.28f));
            draw.AddLine(new(X(i), Y(a.Made)), new(X(j), Y(b.Made)), U(Made), 1.5f * Scale);
            draw.AddLine(new(X(i), Y(a.Win)), new(X(j), Y(b.Win)), U(Win), 2 * Scale);
        }
        if (looks.Length > 0 && now != null) draw.AddCircleFilled(new(X(looks[^1].Key), Y(looks[^1].Value.Win)), 3.5f * Scale, U(Win));
        for (var i = 0; i < steps; i++)
        {
            draw.AddRectFilled(new(X(i) + 0.5f, bottom + 2 * Scale), new(Math.Max(X(i) + 1.5f, X(i + 1) - 0.5f), at.Y + size.Y), U(ColorOf(i == 0 ? Condition.Normal : game.Steps[i - 1].Next)));
            if (game.Losses.GetValueOrDefault(i) >= 0.02 && game.Looks.TryGetValue(i, out var before)) draw.AddCircle(new(X(i), Y(before.Win)), 4.5f * Scale, U(Bad), 0, 1.5f * Scale);
        }
        ImGui.InvisibleButton("##trend", size);
        if (!ImGui.IsItemHovered() || steps == 0) return;
        var n = Math.Clamp((int)((ImGui.GetMousePos().X - at.X) / size.X * span), 0, steps - 1);
        draw.AddLine(new(X(n), at.Y), new(X(n), at.Y + size.Y), U(Faint), 1);
        var step = game.Steps[n];
        var result = step.Success ? "" : $" ({L.T("Failed")})";
        var tip = $"{L.F("Step", n + 1)}  {NameOf(n == 0 ? Condition.Normal : game.Steps[n - 1].Next)}\n{Title(step)}{result}";
        if (game.Looks.TryGetValue(n, out var look)) tip += $"\n{GoalOf(game.Recipe)} {look.Win:P0}  {L.T("Made")} {look.Made:P0}";
        ImGui.SetTooltip(tip);
    }

    private static string Title(LiveStep s) => s.Action == CraftAction.None ? L.T("Unknown") : L.Skill(s.Action);

    private void Moves(Chronicle game, int count)
    {
        if (game.Steps.Count == 0) return;
        using var table = ImRaii.Table("##actions", 5, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.RowBg, new(Width, 0));
        if (!table) return;
        ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthFixed, 26 * Scale);
        ImGui.TableSetupColumn(L.T("Action"), ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn(L.T("Condition"), ImGuiTableColumnFlags.WidthFixed, (L.Language == 2 ? 100 : 80) * Scale);
        ImGui.TableSetupColumn(L.T("Chance"), ImGuiTableColumnFlags.WidthFixed, 64 * Scale);
        ImGui.TableSetupColumn(L.T("Change"), ImGuiTableColumnFlags.WidthFixed, 84 * Scale);
        for (var i = game.Steps.Count - 1; i >= Math.Max(0, game.Steps.Count - count); i--)
        {
            var s = game.Steps[i];
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextDisabled($"{i + 1}");
            ImGui.TableNextColumn();
            Icon(s.Action, game.Recipe.Job, ImGui.GetTextLineHeight());
            ImGui.SameLine(0, 4 * Scale);
            if (s.Success) ImGui.TextUnformatted(Title(s)); else ImGui.TextColored(Bad, Title(s) + " " + L.T("Failed"));
            // 这一步按下时的球色
            var c = i == 0 ? Condition.Normal : game.Steps[i - 1].Next;
            ImGui.TableNextColumn();
            ImGui.TextColored(ColorOf(c), NameOf(c));
            ImGui.TableNextColumn();
            var known = game.Looks.TryGetValue(i, out var before) & game.Looks.TryGetValue(i + 1, out var after);
            if (before != null) ImGui.TextUnformatted($"{before.Win:P0}");
            ImGui.TableNextColumn();
            if (game.Losses.TryGetValue(i, out var loss) && loss >= 0.005)
            {
                ImGui.TextColored(Bad, $"{(loss >= 0.1 ? "??" : loss >= 0.03 ? "?" : "?!")} -{loss * 100:0.#}");
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.F("Loss", L.Skill(s.Suggested), loss * 100));
            }
            else if (known)
            {
                var gain = (after!.Win - before!.Win) * 100;
                if (Math.Abs(gain) >= 0.5) ImGui.TextColored(gain > 0 ? Good : Bad, $"{gain:+0;-0}"); else ImGui.TextDisabled("0");
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("Luck"));
            }
        }
    }

    private static void Thinking(LiveCraft live)
    {
        var (ready, total) = live.Ahead;
        ImGui.TextDisabled(live.Advice is { Ok: true } a
            ? L.F("Stats", live.Depth, a.Nodes, a.ThinkMs, live.Foreseen)
            : $"{L.T("Predict")}  {Math.Min(ready, total)} / {total}");
    }
}
