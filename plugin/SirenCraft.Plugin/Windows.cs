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

    public static readonly Vector4 Warning = new(1f, 0.75f, 0.3f, 1f);

    public override bool DrawConditions() => _settings.ShowHint && _live.Spec != null;

    public override void PreDraw()
    {
        var addon = _gui.GetAddonByName("Synthesis");
        Position = addon.Address != 0 ? addon.Position + new Vector2(addon.ScaledWidth + 4, 0) : null;
        PositionCondition = ImGuiCond.Always;
        if (_live.Advice is { } a) _shown = a;
    }

    public override void Draw()
    {
        if (_live.Spec != null && L.MissionOf(_live.Plan, _live.State) is { } mission) ImGui.TextDisabled(mission);
        if (_live.Notice is { } notice) ImGui.TextColored(Warning, L.Message(notice));
        if (_live.Recipe == null) return;
        AutoPress.Checkbox(_settings, _auto, _save);
        if (_settings.AutoPress) AutoPress.Interval(_settings, _save);
        if (_settings.WarnDelineations && _live.ShortOfDelineations)
            ImGui.TextColored(Warning, _live.Delineations.Now == 0 ? L.T("NoPaper") : L.F("Paper", _live.Delineations.Now, Advisor.SpecialistUses(_live.State)));
        if (Simulator.IsFinished(_live.Spec!, _live.State)) { ImGui.TextUnformatted(L.T("Done")); return; }
        // 正在放技能时先留着上一条，变灰，免得窗口忽大忽小
        var fresh = _live.Advice != null;
        if ((_live.Advice ?? _shown) is not { } a || a.Recipe != _live.Recipe.Id) { ImGui.TextUnformatted(L.T("Busy")); return; }
        using (ImRaii.PushStyle(ImGuiStyleVar.Alpha, 0.45f, !fresh)) Next(a);
        if (_settings.ShowEngine && _live.Game is { } game) { ImGui.Separator(); _panel.Draw(game, _live, 5); }
    }

    private void Next(SolveReply a)
    {
        if (!a.Ok) { ImGui.TextUnformatted(L.Message(a.Error)); return; }
        _panel.Icon(a.Action, _live.Recipe!.Job, 40 * ImGuiHelpers.GlobalScale);
        ImGui.SameLine();
        ImGui.BeginGroup();
        ImGui.TextUnformatted(L.Skill(a.Action));
        ImGui.TextDisabled(L.F("ChanceTime", a.Chance, a.Seconds));
        ImGui.EndGroup();
        var goal = a.GoalQuality <= 0 ? L.T("Finish") : a.GoalQuality >= a.MaxQuality ? L.T("Full")
            : $"{L.T("Quality")} {a.GoalQuality} ({100.0 * a.GoalQuality / a.MaxQuality:0}%)";
        ImGui.TextUnformatted($"{L.T("Goal")}  {goal}");
        if (_settings.ShowEngine || !_settings.ShowOptions || a.Options.Length < 2) return;
        ImGui.Separator();
        foreach (var o in a.Options.Skip(1)) ImGui.TextDisabled($"{L.Skill(o.Action)}  {o.Chance:P0}  {L.F("Seconds", o.Seconds)}");
    }
}

/// <summary>自动按技能的开关，提示窗口和设置里共用。</summary>
internal static class AutoPress
{
    public static void Checkbox(Settings settings, AutoPilot auto, Action save)
    {
        var on = settings.AutoPress;
        if (ImGui.Checkbox(L.T("Auto"), ref on))
        {
            settings.AutoPress = on;
            auto.Reset();
            save();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("AutoTip") + "\n" + L.T("Risk"));
        if (on && auto.Stopped is { } why) ImGui.TextColored(HintWindow.Warning, L.F("Stopped", L.Message(why)));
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
    private readonly RecordsWindow _records;
    public override void OnClose() => _records.Cancel();
    private readonly ReviewWindow _review;
    public override void PreDraw() => WindowName = $"SirenCraft {L.T("Settings")}###SirenCraftSettings";

    public SettingsWindow(Settings settings, Recorder recorder, AutoPilot auto, ReviewWindow review, RecordsWindow records, Action save) : base("SirenCraft 设置###SirenCraftSettings", ImGuiWindowFlags.AlwaysAutoResize) => (_settings, _recorder, _auto, _review, _records, _save) = (settings, recorder, auto, review, records, save);

    public override void Draw()
    {
        var language = L.Language;
        ImGui.SetNextItemWidth(255 * ImGuiHelpers.GlobalScale);
        if (ImGui.Combo(L.T("Language") + "###language", ref language, L.Languages, L.Languages.Length))
        {
            L.Select(language);
            _settings.Language = language;
            _save();
        }
        ImGui.Separator();
        AutoPress.Checkbox(_settings, _auto, _save);
        AutoPress.Interval(_settings, _save);
        ImGui.PushTextWrapPos(490 * ImGuiHelpers.GlobalScale);
        ImGui.TextDisabled(L.T("Risk"));
        ImGui.PopTextWrapPos();
        ImGui.Separator();
        Check(L.T("Show"), _settings.ShowHint, v => _settings.ShowHint = v);
        Check(L.T("Engine"), _settings.ShowEngine, v => _settings.ShowEngine = v);
        if (ImGui.Button(L.T("Demo"))) _review.Demonstrate();
        ImGui.SameLine();
        if (ImGui.Button(L.T("Last"))) _review.Review();
        if (!_settings.ShowEngine) Check(L.T("Options"), _settings.ShowOptions, v => _settings.ShowOptions = v);
        Check(L.T("Highlight"), _settings.HighlightHotbar, v => _settings.HighlightHotbar = v);
        Check(L.T("Warn"), _settings.WarnDelineations, v => _settings.WarnDelineations = v);
        ImGui.Separator();
        string[] goals = [L.T("Best"), L.T("Max"), L.T("Finish")];
        string[] uses = [L.T("Always"), L.T("Expert"), L.T("Never")];
        ImGui.SetNextItemWidth(255 * ImGuiHelpers.GlobalScale);
        var goal = (int)_settings.Goal;
        if (ImGui.Combo(L.T("Goal"), ref goal, goals, goals.Length)) { _settings.Goal = (Aim)goal; _save(); }
        ImGui.SetNextItemWidth(255 * ImGuiHelpers.GlobalScale);
        var use = (int)_settings.Specialist;
        if (ImGui.Combo(L.T("Specialist"), ref use, uses, uses.Length)) { _settings.Specialist = (SpecialistUse)use; _save(); }
        ImGui.TextDisabled(L.T("NextCraft"));
        ImGui.Separator();
        Check(L.T("Record"), _settings.KeepRecords, v => _settings.KeepRecords = v);
        ImGui.TextDisabled(L.T("Privacy"));
        _records.Controls();
        ImGui.TextUnformatted(L.F("Count", _recorder.Crafts));
        Odds(L.T("High"), _recorder.High);
        Odds(L.T("Low"), _recorder.Low);
    }

    private static void Odds(string name, (int Total, int Good) x)
    {
        if (x.Total > 0) ImGui.TextUnformatted($"{name}  {L.T("高品质")} {x.Good} / {x.Total} ({100.0 * x.Good / x.Total:0.0}%)");
    }

    private void Check(string label, bool value, Action<bool> set)
    {
        if (!ImGui.Checkbox(label, ref value)) return;
        set(value);
        _save();
    }
}
