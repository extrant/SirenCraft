using Dalamud.Interface.Utility;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using SirenCraft.Core;

namespace SirenCraft.Plugin;

public sealed class RecordsWindow(Recorder recorder, GameData data)
    : Window("###SirenCraftRecords", ImGuiWindowFlags.AlwaysAutoResize)
{
    private Recorder.Line[] _rows = [];
    private int _selected, _stepPage;
    private const int PageSize = 6, StepPageSize = 10;
    private int? _confirm;
    private bool _failed;

    public override void PreDraw() => WindowName = $"SirenCraft {L.T("Records")}###SirenCraftRecords";
    public override void OnClose() => _rows = [];
    public void Cancel() => _confirm = null;

    public void Open()
    {
        _rows = recorder.Snapshot();
        _selected = _stepPage = 0;
        IsOpen = true;
        BringToFront();
    }

    public void Controls()
    {
        if (ImGui.Button(L.T("Browse"))) Open();
        ImGui.SameLine();
        var count = recorder.Crafts;
        if (_confirm != count || recorder.Saving) Cancel();
        using (ImRaii.Disabled(count == 0 || recorder.Saving))
        using (ImRaii.PushColor(ImGuiCol.Text, HintWindow.Warning))
            if (ImGui.Button(L.T("Clear"))) { _confirm = count; _failed = false; }
        if (_confirm is { } n)
        {
            ImGui.TextColored(HintWindow.Warning, L.F("ConfirmClear", n));
            if (ImGui.Button(L.T("Cancel"))) Cancel();
            ImGui.SameLine();
            using var red = ImRaii.PushColor(ImGuiCol.Text, HintWindow.Warning);
            if (ImGui.Button(L.T("ConfirmDelete")))
            {
                Cancel();
                _failed = !recorder.Clear(data, n);
                _rows = [];
                _selected = _stepPage = 0;
            }
        }
        if (_failed) ImGui.TextColored(HintWindow.Warning, L.T("ArchiveError"));
    }

    private static int Pager(string id, int page, int pages)
    {
        if (pages <= 1) return page;
        using var scope = ImRaii.PushId(id);
        using (ImRaii.Disabled(page == 0))
            if (ImGui.Button("<")) page--;
        ImGui.SameLine();
        ImGui.TextUnformatted($"{page + 1} / {pages}");
        ImGui.SameLine();
        using (ImRaii.Disabled(page + 1 >= pages))
            if (ImGui.Button(">")) page++;
        return page;
    }

    public override void Draw()
    {
        var width = (L.Language == 2 ? 600 : 515) * ImGuiHelpers.GlobalScale;
        if (_rows.Length != recorder.Crafts)
        {
            var old = _rows.ElementAtOrDefault(_selected);
            _rows = recorder.Snapshot();
            _selected = old == null ? 0 : Math.Max(0, Array.IndexOf(_rows, old));
            _stepPage = 0;
        }
        ImGui.TextDisabled(L.F("Count", _rows.Length));
        ImGui.Dummy(new(width, 0));
        if (_rows.Length == 0) { ImGui.TextDisabled(L.T("ArchiveEmpty")); return; }

        var page = Pager("crafts", _selected / PageSize, (_rows.Length + PageSize - 1) / PageSize);
        if (page != _selected / PageSize) { _selected = page * PageSize; _stepPage = 0; }
        for (var i = page * PageSize; i < Math.Min(_rows.Length, (page + 1) * PageSize); i++)
        {
            var row = _rows[i];
            var recipe = data.Recipes.TryGetValue(row.Recipe, out var r) ? L.Item(r) : $"#{row.Recipe}";
            var label = $"{row.Time.ToLocalTime():yyyy-MM-dd HH:mm:ss}    {recipe}";
            if (ImGui.Selectable($"{label}###record{i}", i == _selected))
            {
                _selected = i;
                _stepPage = 0;
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{recipe}  #{row.Recipe}");
        }

        var craft = _rows[_selected];
        var result = craft.Outcome switch
        {
            CraftOutcome.Completed => "Made", CraftOutcome.BelowRequirement => "Partial",
            CraftOutcome.Broken => "Failed", _ => "Interrupted"
        };
        ImGui.TextUnformatted($"{L.T(result)}   ·   {L.F("Steps", craft.Steps.Count)}");
        ImGui.TextUnformatted($"{L.T("Quality")}  {craft.Quality} / {craft.MaxQuality}     {L.T(craft.Auto ? "Automatic" : "Manual")}");
        _stepPage = Pager("steps", _stepPage, (craft.Steps.Count + StepPageSize - 1) / StepPageSize);
        using var table = ImRaii.Table("##history", 4, ImGuiTableFlags.RowBg, new(width, 0));
        if (!table) return;
        ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthFixed, 32 * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn(L.T("Action"), ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn(L.T("Suggested"), ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn(L.T("NextState"), ImGuiTableColumnFlags.WidthFixed, 125 * ImGuiHelpers.GlobalScale);
        ImGui.TableHeadersRow();
        for (var i = _stepPage * StepPageSize; i < Math.Min(craft.Steps.Count, (_stepPage + 1) * StepPageSize); i++)
        {
            var step = craft.Steps[i];
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextDisabled($"{i+1}");
            ImGui.TableNextColumn();
            var label = L.Skill(step.Action);
            if (step.Success) ImGui.TextUnformatted(label);
            else ImGui.TextColored(HintWindow.Warning, label + " " + L.T("Failed"));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(step.Suggested == CraftAction.None ? "-" : L.Skill(step.Suggested));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(EnginePanel.NameOf(step.Next));
        }
    }
}
