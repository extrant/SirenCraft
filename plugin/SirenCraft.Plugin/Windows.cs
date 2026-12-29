using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using SirenCraft.Core;
using SirenCraft.Solver;

namespace SirenCraft.Plugin;

/// <summary>制作时贴在制作界面旁边的提示。</summary>
public sealed class HintWindow : Window
{
    private readonly LiveCraft _live;
    private readonly Settings _settings;
    private readonly IGameGui _gui;
    private readonly EnginePanel _panel;
    private readonly AutoPilot _auto;
    private readonly Action _save;
    private SolveReply? _shown;

    public HintWindow(LiveCraft live, Settings settings, IGameGui gui, EnginePanel panel, AutoPilot auto, Action save) : base("###SirenCraftHint", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoSavedSettings)
    {
        (_live, _settings, _gui, _panel, _auto, _save) = (live, settings, gui, panel, auto, save);
        (IsOpen, RespectCloseHotkey) = (true, false);
    }

    public static Vector4 Warning => Journal.Red;

    public override bool DrawConditions() => _settings.ShowHint && _live.Spec != null;

    public override void PreDraw()
    {
        var addon = _gui.GetAddonByName("Synthesis");
        if (addon.Address == 0) { Position = null; return; }
        var viewport = ImGui.GetMainViewport();
        var width = Journal.Width + 44 * Journal.S;
        var origin = addon.Position;
        var x = origin.X + addon.ScaledWidth + 5;
        if (x + width > viewport.WorkSize.X && origin.X > width + 5) x = origin.X - width - 5;
        Position = new Vector2(Math.Clamp(x, 0, Math.Max(0, viewport.WorkSize.X - width)),
            Math.Clamp(origin.Y, 0, Math.Max(0, viewport.WorkSize.Y - 260 * Journal.S)));
        ImGui.SetNextWindowSizeConstraints(Vector2.Zero, new Vector2(viewport.WorkSize.X, Math.Max(230 * Journal.S, viewport.WorkSize.Y - (Position?.Y ?? 0) - 8)));
        PositionCondition = ImGuiCond.Always;
        if (_live.Advice is { } a) _shown = a;
        else if (_live.State.Step == 1) _shown = null;
    }

    public override void Draw()
    {
        Journal.Page(false);
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + Journal.Width);
        try
        {
            if (_live.Spec != null && L.MissionOf(_live.Plan, _live.State) is { } mission) ImGui.TextDisabled(mission);
            if (_live.Notice is { } notice) ImGui.TextColored(Warning, L.Message(notice));
            if (_live.Recipe == null) return;
            if (Simulator.IsFinished(_live.Spec!, _live.State)) { ImGui.TextUnformatted(L.T("Done")); return; }
            var advice = _live.Advice ?? _shown;
            if (advice != null && advice.Recipe == _live.Recipe.Id && advice.Step == _live.State.Step)
            {
                using var fade = ImRaii.PushStyle(ImGuiStyleVar.Alpha, 0.6f, _live.Advice == null);
                Journal.Recommendation(_panel, _live, advice);
            }
            else Journal.Waiting(_live);
            var expanded = _settings.ShowEngine && !_settings.CompactJournal;
            if (_settings.WarnDelineations && _live.ShortOfDelineations)
                ImGui.TextColored(Warning, _live.Delineations.Now == 0 ? L.T("NoPaper") : L.F("Paper", _live.Delineations.Now, Advisor.SpecialistUses(_live.State)));
            AutoPress.Notice(_settings, _auto);
            if (expanded && _live.Game is { } game) _panel.Draw(game, _live, 5);
            else if (!_settings.ShowEngine && _settings.ShowOptions && advice is { Ok: true } && advice.Step == _live.State.Step)
                foreach (var o in advice.Options.Skip(1)) ImGui.TextDisabled($"{L.Skill(o.Action)}  {o.Chance:P0}  {L.F("Seconds", o.Seconds)}");
            if (Journal.Footer(expanded, _settings, _auto, _save))
            {
                _settings.CompactJournal = expanded;
                _settings.ShowEngine = true;
                _save();
            }
        }
        finally { ImGui.PopTextWrapPos(); }
    }
}

/// <summary>自动按技能的开关，提示窗口和设置里共用。</summary>
internal static class AutoPress
{
    public static void Checkbox(Settings settings, AutoPilot auto, Action save, bool notice = true)
    {
        var on = settings.AutoPress;
        if (Journal.Checkbox(L.T("Auto"), ref on))
        {
            settings.AutoPress = on;
            auto.Reset();
            save();
        }
        if (ImGui.IsItemHovered())
        {
            using var ink = ImRaii.PushColor(ImGuiCol.Text, Journal.Ink);
            ImGui.SetTooltip(L.T("AutoTip") + "\n" + L.T("Risk"));
        }
        if (notice) Notice(settings, auto);
    }

    public static void Notice(Settings settings, AutoPilot auto)
    {
        if (settings.AutoPress && auto.Stopped is { } why) ImGui.TextColored(HintWindow.Warning, L.F("Stopped", L.Message(why)));
    }

    public static void Interval(Settings settings, Action save)
    {
        var ms = settings.IntervalMs;
        ImGui.SetNextItemWidth(150 * ImGuiHelpers.GlobalScale);
        if (ImGui.SliderInt(L.T("Interval") + "##SirenCraftInterval", ref ms, 0, 3000, "%d ms"))
            settings.IntervalMs = Math.Clamp(ms, 0, 10_000);
        if (ImGui.IsItemDeactivatedAfterEdit()) save();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("IntervalTip"));
    }
}

/// <summary>还没开工时，在制作笔记旁边提醒图纸不够。</summary>
public sealed class PrepareWindow : Window
{
    private readonly GameReader _reader;
    private readonly Settings _settings;
    private readonly IGameGui _gui;
    private (int Have, int Need)? _short;

    public PrepareWindow(GameReader reader, Settings settings, IGameGui gui) : base("###SirenCraftPrepare", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoSavedSettings)
    {
        (_reader, _settings, _gui) = (reader, settings, gui);
        (IsOpen, RespectCloseHotkey) = (true, false);
    }

    public override bool DrawConditions() => _settings.WarnDelineations && (_short = _reader.ShortBeforeCrafting()) != null;

    public override void PreDraw()
    {
        var addon = _gui.GetAddonByName("RecipeNote");
        Position = addon.Address != 0 ? addon.Position + new Vector2(8, addon.ScaledHeight + 4) : null;
        PositionCondition = ImGuiCond.Always;
    }

    public override void Draw()
    {
        Journal.Page(false);
        if (_short is not { } x) return;
        ImGui.TextColored(HintWindow.Warning, L.F("Paper", x.Have, x.Need));
        ImGui.TextUnformatted(L.T("PaperTip"));
    }
}

public sealed class SettingsWindow : Window
{
    private readonly Settings _settings;
    private readonly Recorder _recorder;
    private readonly Action _save;
    private readonly AutoPilot _auto;
    private readonly ReviewWindow _review;
    private readonly RecordsWindow _records;
    public override void OnClose() => _records.Cancel();
    public override void PreDraw() => WindowName = $"SirenCraft {L.T("Settings")}###SirenCraftSettings";

    public SettingsWindow(Settings settings, Recorder recorder, AutoPilot auto, ReviewWindow review, RecordsWindow records, Action save) : base("SirenCraft 设置###SirenCraftSettings", ImGuiWindowFlags.AlwaysAutoResize) => (_settings, _recorder, _auto, _review, _records, _save) = (settings, recorder, auto, review, records, save);

    public override void Draw()
    {
        Journal.Page();
        var width = (L.Language is 2 or 3 ? 545 : 465) * Journal.S;
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
        var language = L.Language;
        if (Choice(L.T("Language"), "language", ref language, L.Languages, width))
        {
            L.Select(language);
            _settings.Language = language;
            _save();
        }
        var night = _settings.Night ? 1 : 0;
        if (Choice(L.T("Appearance"), "appearance", ref night, [L.T("Day"), L.T("Night")], width))
        {
            _settings.Night = Journal.Night = night == 1;
            _save();
        }
        Journal.Section(L.T("Strategy"), width);
        AutoPress.Checkbox(_settings, _auto, _save);
        AutoPress.Interval(_settings, _save);
        ImGui.TextDisabled(L.T("Risk"));
        string[] goals = [L.T("Best"), L.T("Max"), L.T("Finish")];
        string[] uses = [L.T("Always"), L.T("Expert"), L.T("Never")];
        var goal = (int)_settings.Goal;
        if (Choice(L.T("Goal"), "goal", ref goal, goals, width)) { _settings.Goal = (Aim)goal; _save(); }
        var use = (int)_settings.Specialist;
        if (Choice(L.T("Specialist"), "specialist", ref use, uses, width)) { _settings.Specialist = (SpecialistUse)use; _save(); }
        ImGui.TextDisabled(L.T("NextCraft"));
        Journal.Section(L.T("Display"), width);
        Check(L.T("Show"), _settings.ShowHint, v => _settings.ShowHint = v);
        Check(L.T("Engine"), _settings.ShowEngine, v => { _settings.ShowEngine = v; _settings.CompactJournal = false; });
        if (!_settings.ShowEngine) Check(L.T("Options"), _settings.ShowOptions, v => _settings.ShowOptions = v);
        Check(L.T("Highlight"), _settings.HighlightHotbar, v => _settings.HighlightHotbar = v);
        Check(L.T("Warn"), _settings.WarnDelineations, v => _settings.WarnDelineations = v);
        if (ImGui.Button(L.T("Demo"))) _review.Demonstrate();

        Journal.Section(L.T("Records"), width);
        Check(L.T("Record"), _settings.KeepRecords, v => _settings.KeepRecords = v);
        ImGui.TextDisabled(L.T("Privacy"));
        ImGui.TextUnformatted(L.F("Count", _recorder.Crafts));
        if (ImGui.Button(L.T("Last"))) _review.Review();
        ImGui.SameLine();
        _records.Controls();
        Odds(L.T("High"), _recorder.High);
        Odds(L.T("Low"), _recorder.Low);
        ImGui.PopTextWrapPos();
    }

    /// <summary>名称在左、选项靠右的一行。</summary>
    private static bool Choice(string label, string id, ref int value, string[] options, float width)
    {
        var x = ImGui.GetCursorPosX();
        var box = Math.Min(width - ImGui.CalcTextSize(label).X - 12 * Journal.S, 236 * Journal.S);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        ImGui.SameLine(x + width - box);
        ImGui.SetNextItemWidth(box);
        using var menu = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(8, 6) * Journal.S);
        return ImGui.Combo("###" + id, ref value, options, options.Length);
    }

    private static void Odds(string name, (int Total, int Good) x)
    {
        if (x.Total > 0) ImGui.TextUnformatted($"{name}  {L.T("高品质")} {x.Good} / {x.Total} ({100.0 * x.Good / x.Total:0.0}%)");
    }

    private void Check(string label, bool value, Action<bool> set)
    {
        if (!Journal.Checkbox(label, ref value)) return;
        set(value);
        _save();
    }
}
