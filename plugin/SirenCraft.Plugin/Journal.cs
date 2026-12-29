using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using SirenCraft.Core;
using SirenCraft.Solver;

namespace SirenCraft.Plugin;

/// <summary>制图手稿的画法：纸面、图框、墨线和顶部的标题栏。</summary>
internal static class Journal
{
    public static float S => ImGuiHelpers.GlobalScale;
    public static float Width => (L.Language switch { 2 => 490, 3 => 450, 4 => 440, _ => 390 }) * S;
    /// <summary>夜间用蓝图配色：深蓝纸、浅色墨线。</summary>
    public static bool Night;
    private static Vector4 Pick(uint day, uint night) => Color(Night ? night : day);
    public static Vector4 Ink => Pick(0x27343A, 0xE8E3D2);
    public static Vector4 Line => Pick(0x27343A, 0x8CA3AF);
    public static Vector4 Muted => Pick(0x546167, 0xA3B3BB);
    public static Vector4 Red => Pick(0x96332A, 0xF2917F);
    public static Vector4 Green => Pick(0x1F5A4A, 0x82CDA8);
    public static Vector4 Paper => Pick(0xEEE8D6, 0x1D2C39);
    internal static IFontHandle Display = null!;
    internal static ISharedImmediateTexture? Sheet, NightSheet;
    internal const float DisplaySize = 30, Row = 34;
    /// <summary>图框离窗口边的距离，和窗口内边距</summary>
    private const float Inset = 7, Pad = 20;

    internal static Vector4 Color(uint rgb, float alpha = 1) =>
        new((rgb >> 16 & 255) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f, alpha);
    internal static uint C(Vector4 color, float alpha = 1) => ImGui.GetColorU32(color with { W = color.W * alpha });

    private static readonly (ImGuiCol, Vector4)[] Day =
    [
        (ImGuiCol.WindowBg, Color(0xEEE8D6)), (ImGuiCol.PopupBg, Color(0xF4EFE0)), (ImGuiCol.ChildBg, default), (ImGuiCol.Text, Color(0x27343A)),
        (ImGuiCol.TextDisabled, Color(0x546167)), (ImGuiCol.Border, Color(0x6F7A78)),
        (ImGuiCol.TitleBg, Color(0xCFCAB8)), (ImGuiCol.TitleBgActive, Color(0xDAD4C1)),
        (ImGuiCol.TitleBgCollapsed, Color(0xCFCAB8)), (ImGuiCol.Separator, Color(0x27343A, .4f)),
        (ImGuiCol.FrameBg, Color(0xF7F3E7)), (ImGuiCol.FrameBgHovered, Color(0xDDE3D6)),
        (ImGuiCol.FrameBgActive, Color(0xCBD6CB)), (ImGuiCol.CheckMark, Color(0x1F5A4A)),
        (ImGuiCol.Button, Color(0xE2DCC9)), (ImGuiCol.ButtonHovered, Color(0xD0DACE)),
        (ImGuiCol.ButtonActive, Color(0xBBCBBF)), (ImGuiCol.Header, Color(0x1F5A4A, .16f)),
        (ImGuiCol.HeaderHovered, Color(0x1F5A4A, .10f)), (ImGuiCol.HeaderActive, Color(0x1F5A4A, .24f)),
        (ImGuiCol.TableRowBg, default), (ImGuiCol.TableRowBgAlt, Color(0x27343A, .045f)), (ImGuiCol.TableHeaderBg, Color(0x27343A, .10f)),
        (ImGuiCol.TableBorderLight, Color(0x27343A, .2f)), (ImGuiCol.TableBorderStrong, Color(0x27343A, .5f)),
        (ImGuiCol.ScrollbarBg, Color(0x27343A, .06f)), (ImGuiCol.ScrollbarGrab, Color(0x8B9593)),
        (ImGuiCol.ScrollbarGrabHovered, Color(0x546167)), (ImGuiCol.ScrollbarGrabActive, Color(0x27343A)),
    ];
    // 键和日间一一对应，弹出时按同样的个数
    private static readonly (ImGuiCol, Vector4)[] Dark =
    [
        (ImGuiCol.WindowBg, Color(0x1D2C39)), (ImGuiCol.PopupBg, Color(0x243644)), (ImGuiCol.ChildBg, default), (ImGuiCol.Text, Color(0xE8E3D2)),
        (ImGuiCol.TextDisabled, Color(0xA3B3BB)), (ImGuiCol.Border, Color(0x5F7683)),
        (ImGuiCol.TitleBg, Color(0x15212B)), (ImGuiCol.TitleBgActive, Color(0x182733)),
        (ImGuiCol.TitleBgCollapsed, Color(0x15212B)), (ImGuiCol.Separator, Color(0x8CA3AF, .4f)),
        (ImGuiCol.FrameBg, Color(0x15222D)), (ImGuiCol.FrameBgHovered, Color(0x294250)),
        (ImGuiCol.FrameBgActive, Color(0x31505C)), (ImGuiCol.CheckMark, Color(0x82CDA8)),
        (ImGuiCol.Button, Color(0x2A3E4C)), (ImGuiCol.ButtonHovered, Color(0x35535D)),
        (ImGuiCol.ButtonActive, Color(0x3F6668)), (ImGuiCol.Header, Color(0x82CDA8, .20f)),
        (ImGuiCol.HeaderHovered, Color(0x82CDA8, .13f)), (ImGuiCol.HeaderActive, Color(0x82CDA8, .28f)),
        (ImGuiCol.TableRowBg, default), (ImGuiCol.TableRowBgAlt, Color(0xE8E3D2, .04f)), (ImGuiCol.TableHeaderBg, Color(0xE8E3D2, .09f)),
        (ImGuiCol.TableBorderLight, Color(0x8CA3AF, .25f)), (ImGuiCol.TableBorderStrong, Color(0x8CA3AF, .5f)),
        (ImGuiCol.ScrollbarBg, Color(0x0E1820, .35f)), (ImGuiCol.ScrollbarGrab, Color(0x5F7683)),
        (ImGuiCol.ScrollbarGrabHovered, Color(0x8CA3AF)), (ImGuiCol.ScrollbarGrabActive, Color(0xE8E3D2)),
    ];

    internal readonly struct Theme : IDisposable
    {
        public Theme()
        {
            foreach (var (key, value) in Night ? Dark : Day) ImGui.PushStyleColor(key, value);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Pad, 16) * S);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8, 4) * S);
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(9, 7) * S);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 0);
            ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 0);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 2 * S);
        }
        public void Dispose()
        {
            ImGui.PopStyleVar(7);
            ImGui.PopStyleColor(Day.Length);
        }
    }

    /// <summary>铺纸、画图框。图框固定在窗口上，内容可以在里面滚动。</summary>
    public static void Page(bool titled = true)
    {
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetWindowPos() + new Vector2(1, titled ? ImGui.GetFrameHeight() : 1);
        var end = ImGui.GetWindowPos() + ImGui.GetWindowSize() - new Vector2(ImGui.GetScrollMaxY() > 0 ? ImGui.GetStyle().ScrollbarSize + 1 : 1, 1);
        if (end.Y <= p.Y || end.X <= p.X) return;
        dl.PushClipRect(p, end, false);
        if ((Night ? NightSheet : Sheet)?.GetWrapOrDefault() is { } paper)
            for (var y = p.Y; y < end.Y; y += paper.Height)
                for (var x = p.X; x < end.X; x += paper.Width)
                    dl.AddImage(paper.Handle, new(x, y), new(x + paper.Width, y + paper.Height), Vector2.Zero, Vector2.One, C(Vector4.One));
        var edge = Pick(0x7A6A45, 0x08111A);
        uint shade = C(edge, Night ? .4f : .2f), clear = C(edge, 0);
        var e = 12 * S;
        dl.AddRectFilledMultiColor(p, new(p.X + e, end.Y), shade, clear, clear, shade);
        dl.AddRectFilledMultiColor(new(end.X - e, p.Y), end, clear, shade, shade, clear);
        dl.AddRectFilledMultiColor(p, new(end.X, p.Y + e), shade, shade, clear, clear);
        dl.AddRectFilledMultiColor(new(p.X, end.Y - e), end, clear, clear, shade, shade);
        var inset = new Vector2(Inset * S);
        dl.AddRect(p + inset, end - inset, C(Line), 0, ImDrawFlags.None, 1.5f * S);
        dl.PopClipRect();
    }

    /// <summary>横贯图框的墨线，粗线分大块，细线分小块。</summary>
    public static void Rule(float width, bool heavy = true)
    {
        var at = ImGui.GetCursorScreenPos();
        Bleed(at, width, heavy);
        ImGui.Dummy(new(width, 1));
    }

    private static void Bleed(Vector2 at, float width, bool heavy)
    {
        var (dl, out_) = (ImGui.GetWindowDrawList(), (Pad - Inset) * S);
        var win = ImGui.GetWindowPos();
        dl.PushClipRect(win, win + ImGui.GetWindowSize(), false);
        dl.AddLine(at - new Vector2(out_, 0), at + new Vector2(width + out_ - 2, 0), C(Line, heavy ? 1 : .4f), heavy ? 1.5f * S : 1);
        dl.PopClipRect();
    }

    public static void Section(string title, float width)
    {
        ImGui.Dummy(new(width, 2 * S));
        Rule(width);
        ImGui.TextColored(Green, title);
    }

    /// <summary>用大字号写一行，太长就缩小到放得下。</summary>
    private static void Big(ImDrawListPtr dl, Vector2 at, string text, float size, Vector4 color, float room, bool right = false)
    {
        using var _ = Display.Push();
        var scale = size * S / ImGui.GetFontSize();
        var w = ImGui.CalcTextSize(text).X * scale;
        if (w > room) (scale, w) = (Math.Max(scale * room / w, .5f * size * S / ImGui.GetFontSize()), room);
        var h = ImGui.GetFontSize() * scale;
        dl.AddText(ImGui.GetFont(), h, new(right ? at.X + room - w : at.X, at.Y - h / 2), C(color), text);
    }

    /// <summary>把一行字截到放得下。</summary>
    internal static string Fit(string text, float room)
    {
        if (ImGui.CalcTextSize(text).X <= room) return text;
        var n = text.Length;
        while (n > 1 && ImGui.CalcTextSize(text[..n] + "…").X > room) n--;
        return text[..n] + "…";
    }

    public static void Waiting(LiveCraft live) => Recommendation(null, live, null);

    /// <summary>标题栏：左边是下一步按什么，右边三格是达标率、剩余时间和目标。没有建议时画同样大小的空栏。</summary>
    public static void Recommendation(EnginePanel? panel, LiveCraft live, SolveReply? a)
    {
        if (a is { Ok: false }) { ImGui.TextColored(Red, L.Message(a.Error)); return; }
        var dl = ImGui.GetWindowDrawList();
        var at = ImGui.GetCursorScreenPos();
        var (h, line) = (3 * Row * S, ImGui.GetTextLineHeight());
        var cells = (L.Language is 2 or 3 or 4 ? 172 : 132) * S;
        var split = at.X + Width + (Pad - Inset) * S - cells;
        var top = at.Y - 6 * S;
        var mid = top + h / 2;
        var icon = 58 * S;
        var box = new Vector2(at.X, mid - icon / 2);
        dl.AddRect(box - new Vector2(4 * S), box + new Vector2(icon + 4 * S), C(Line), 0, ImDrawFlags.None, 1);
        var text = box.X + icon + 16 * S;
        var room = split - text - 10 * S;
        if (a != null && panel != null)
        {
            panel.IconAt(dl, a.Action, live.Recipe!.Job, box, icon);
            Big(dl, new(text, mid - 13 * S), L.Skill(a.Action), DisplaySize, Ink, room);
        }
        else dl.AddText(new(text, mid - 13 * S - line / 2), C(Muted), L.T("Busy"));
        var c = live.State.Condition;
        var y = mid + 20 * S;
        dl.AddRectFilled(new(text, y - 5 * S), new(text + 10 * S, y + 5 * S), C(EnginePanel.ColorOf(c)));
        var name = EnginePanel.NameOf(c);
        dl.AddText(new(text + 16 * S, y - line / 2), C(Ink), name);
        if (a != null) dl.AddText(new(text + 30 * S + ImGui.CalcTextSize(name).X, y - line / 2), C(Muted), $"{Simulator.CPCost(live.State, a.Action)} CP");

        dl.AddLine(new(split, top - 2 * S), new(split, top + h), C(Line), 1);
        var right = at.X + Width;
        for (var i = 0; i < 3; i++)
        {
            var cy = top + (i + .5f) * Row * S;
            var label = L.T(i == 0 ? "Chance" : i == 1 ? "TimeLeft" : "Goal");
            dl.AddText(new(split + 11 * S, cy - line / 2), C(Muted), label);
            if (i > 0) dl.AddLine(new(split, cy - Row * S / 2), new(right + (Pad - Inset) * S - 1, cy - Row * S / 2), C(Line, .4f), 1);
            var from = split + 17 * S + ImGui.CalcTextSize(label).X;
            if (a == null) { dl.AddText(new(right - ImGui.CalcTextSize("…").X, cy - line / 2), C(Muted), "…"); continue; }
            if (i == 0) Big(dl, new(from, cy), $"{a.Chance * 100:0.#}%", 21, a.Chance < .5 ? Red : Green, right - from, true);
            else
            {
                var value = Fit(i == 1 ? L.F("Seconds", a.Seconds) : a.GoalQuality <= 0 ? L.T("Made") : $"{a.GoalQuality}", right - from);
                dl.AddText(new(right - ImGui.CalcTextSize(value).X, cy - line / 2), C(Ink), value);
            }
        }
        // 提示放在各格上，说明收在里面，版面只留数字
        ImGui.Dummy(new(Width, h - 6 * S));
        if (ImGui.IsItemHovered() && a != null)
        {
            var m = ImGui.GetMousePos();
            if (m.X < split) { if (m.X < text) ImGui.SetTooltip($"{L.Skill(a.Action)}\n{L.T(Phases.PurposeOf(a.Action))}"); }
            else if (m.Y < top + Row * S) panel!.ChanceTip(live);
            else if (m.Y < top + 2 * Row * S) panel!.StatsTip(live);
            else ImGui.SetTooltip(a.GoalQuality <= 0 ? L.T("Finish") : $"{L.T("Quality")} {a.GoalQuality} / {a.MaxQuality} ({100.0 * a.GoalQuality / a.MaxQuality:0}%)");
        }
        ImGui.SetCursorScreenPos(new(at.X, top + h));
    }

    /// <summary>图纸底栏：左边是自动按技能，右边展开或收起。</summary>
    public static bool Footer(bool expanded, Settings? settings = null, AutoPilot? auto = null, Action? save = null)
    {
        Rule(Width, !expanded);
        var row = ImGui.GetCursorScreenPos();
        if (settings != null) AutoPress.Checkbox(settings, auto!, save!, false);
        else { ImGui.AlignTextToFramePadding(); ImGui.TextDisabled(L.T("Simulation")); }
        var title = L.T(expanded ? "Collapse" : "Expand");
        var size = new Vector2(ImGui.CalcTextSize(title).X, ImGui.GetFrameHeight());
        ImGui.SetCursorScreenPos(new(row.X + Width - size.X, row.Y));
        var clicked = ImGui.InvisibleButton("###analysis", size);
        var color = C(ImGui.IsItemActive() ? Red : ImGui.IsItemHovered() ? Green : Ink);
        var at = ImGui.GetItemRectMin() + new Vector2(0, (size.Y - ImGui.GetTextLineHeight()) / 2);
        var dl = ImGui.GetWindowDrawList();
        dl.AddText(at, color, title);
        var under = at.Y + ImGui.GetTextLineHeight() + 2 * S;
        dl.AddLine(new(at.X, under), new(at.X + size.X, under), color, 1);
        return clicked;
    }

    /// <summary>比输入框矮一些的复选框。</summary>
    public static bool Checkbox(string label, ref bool on)
    {
        using var _ = ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(8, 1.5f) * S);
        return ImGui.Checkbox(label, ref on);
    }
}
