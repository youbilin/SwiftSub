using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SwiftSub.Native;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels.Generator;

namespace SwiftSub.ViewModels.Settings;

/// <summary>
/// ViewModel for the「设置 → 模板」page, supporting both the preset/custom templates list
/// and the full independent accordion Template Editor session.
/// </summary>
public sealed partial class TemplatesViewModel : ObservableObject, IDisposable
{
    private readonly IEngineClient _engine;
    private readonly MainShellViewModel _shell;
    private readonly GeneratorViewModel _generator;
    private bool _disposed;

    public static readonly IReadOnlyList<(string Id, string Label)> BuiltinModuleChips =
    [
        ("ai", "AI 服务"),
        ("google", "Google"),
        ("youtube", "YouTube"),
        ("streaming", "国际流媒体"),
        ("telegram", "Telegram"),
        ("apple", "Apple"),
        ("microsoft", "Microsoft"),
        ("github", "GitHub"),
        ("gaming", "游戏平台"),
        ("bilibili", "哔哩哔哩"),
        ("cn_direct", "国内直连"),
        ("ads", "广告拦截"),
    ];

    [ObservableProperty]
    public partial bool IsEditorOpen { get; set; }

    [ObservableProperty]
    public partial long? EditTemplateId { get; set; }

    [ObservableProperty]
    public partial string EditorName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial Preset EditorBasePreset { get; set; } = Preset.Standard;

    [ObservableProperty]
    public partial string? ExpandedGroupName { get; set; }

    [ObservableProperty]
    public partial string NewGroupName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial GroupKind NewGroupKind { get; set; } = GroupKind.Select;

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    public ObservableCollection<BuiltinPresetCard> Builtins { get; } = [];
    public ObservableCollection<CustomTemplateCard> CustomTemplates { get; } = [];
    public ObservableCollection<TemplateGroupRow> EditorGroups { get; } = [];
    public ObservableCollection<string> EnabledModules { get; } = [];
    public ObservableCollection<RuleSetItem> EditorRuleSets { get; } = [];
    public ObservableCollection<ManualRuleItem> EditorManualRules { get; } = [];

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasCustomTemplates => CustomTemplates.Count > 0;

    public TemplatesViewModel(
        IEngineClient engine,
        MainShellViewModel shell,
        GeneratorViewModel generator)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _generator = generator ?? throw new ArgumentNullException(nameof(generator));

        _shell.EngineEventDispatched += OnEngineEventDispatched;
    }

    public void RefreshList()
    {
        if (!_engine.IsStarted)
        {
            return;
        }

        try
        {
            var list = _engine.ListTemplates();
            Builtins.Clear();
            foreach (var b in list.Builtins)
            {
                Builtins.Add(b);
            }

            CustomTemplates.Clear();
            foreach (var c in list.Custom)
            {
                CustomTemplates.Add(c);
            }

            OnPropertyChanged(nameof(HasCustomTemplates));
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public void ApplyBuiltinPreset(Preset preset)
    {
        try
        {
            ErrorMessage = null;
            _engine.ApplyTemplate(new TemplateTarget.BuiltinPreset(preset));
            RefreshList();
            _generator.RefreshWorkspace();
            _shell.ShowToast(ToastSeverity.Success, $"已应用内置预设模板（可按 Ctrl+Z 撤销）");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public void ApplyCustomTemplate(long templateId)
    {
        try
        {
            ErrorMessage = null;
            _engine.ApplyTemplate(new TemplateTarget.CustomTemplate(templateId));
            RefreshList();
            _generator.RefreshWorkspace();
            _shell.ShowToast(ToastSeverity.Success, "已应用自定义模板（可按 Ctrl+Z 撤销）");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public void DeleteCustomTemplate(long templateId)
    {
        try
        {
            ErrorMessage = null;
            _engine.DeleteCustomTemplate(templateId);
            RefreshList();
            _shell.ShowToast(ToastSeverity.Info, "已删除自定义模板");
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    // -------------------------------------------------------------------------
    // Independent Template Editor Lifecycle & Mutations
    // -------------------------------------------------------------------------

    public void OpenBlankEditor(string name = "新建空白模板") =>
        OpenEditor(new OpenTemplateMode.Blank(name));

    public void OpenCopyPresetEditor(Preset preset, string name) =>
        OpenEditor(new OpenTemplateMode.CopyPreset(preset, name));

    public void OpenFromCurrentEditor(string name = "当前工作区模板") =>
        OpenEditor(new OpenTemplateMode.FromCurrent(name));

    public void OpenEditCustomEditor(long templateId) =>
        OpenEditor(new OpenTemplateMode.EditCustom(templateId));

    private void OpenEditor(OpenTemplateMode mode)
    {
        try
        {
            ErrorMessage = null;
            var snap = _engine.OpenTemplateEditor(mode);
            ApplyEditorSnapshot(snap);
            IsEditorOpen = true;
            ExpandedGroupName = null;
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    public void CloseEditor()
    {
        if (IsEditorOpen && _engine.IsStarted)
        {
            _engine.CloseTemplateEditor();
        }

        IsEditorOpen = false;
        ExpandedGroupName = null;
        ErrorMessage = null;
        RefreshList();
    }

    [RelayCommand]
    public void SaveTemplate() => _ = SaveEditor();

    public long? SaveEditor()
    {
        if (!IsEditorOpen || !_engine.IsStarted)
        {
            return null;
        }

        try
        {
            ErrorMessage = null;
            if (!string.IsNullOrWhiteSpace(EditorName))
            {
                _ = _engine.TemplateEditorMutate(new TemplateEditorAction.SetName(EditorName.Trim()));
            }

            var id = _engine.SaveTemplateEditor();
            _engine.CloseTemplateEditor();
            IsEditorOpen = false;
            ExpandedGroupName = null;
            RefreshList();
            _shell.ShowToast(ToastSeverity.Success, $"已保存模板「{EditorName}」");
            return id;
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            return null;
        }
    }

    public bool MutateEditor(TemplateEditorAction action)
    {
        try
        {
            ErrorMessage = null;
            var snap = _engine.TemplateEditorMutate(action);
            ApplyEditorSnapshot(snap);
            return true;
        }
        catch (SwiftSubEngineException ex)
        {
            ErrorMessage = ex.Message;
            return false;
        }
    }

    [RelayCommand]
    public void CreateEditorGroup()
    {
        var name = NewGroupName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ErrorMessage = "请输入策略组名称";
            return;
        }

        if (MutateEditor(new TemplateEditorAction.CreateGroup(name, NewGroupKind)))
        {
            NewGroupName = string.Empty;
            ExpandedGroupName = name;
        }
    }

    public IReadOnlyList<RuleCatalogCandidate> SearchRuleCatalog(string targetGroup, string? sourceFilter, string? query) =>
        _engine.SearchRuleCatalog(targetGroup, sourceFilter, query);

    public bool IsModuleEnabled(string moduleId) =>
        EnabledModules.Contains(moduleId, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<RuleSetItem> RuleSetsForGroup(string groupName) =>
        [.. EditorRuleSets.Where(r => string.Equals(r.Target, groupName, StringComparison.Ordinal))];

    public IReadOnlyList<ManualRuleItem> ManualRulesForGroup(string groupName) =>
        [.. EditorManualRules.Where(r => string.Equals(r.Target, groupName, StringComparison.Ordinal))];

    public bool TryDismissOverlay()
    {
        if (!IsEditorOpen)
        {
            return false;
        }

        if (ExpandedGroupName is not null)
        {
            ExpandedGroupName = null;
            return true;
        }

        CloseEditor();
        return true;
    }

    partial void OnErrorMessageChanged(string? value) => OnPropertyChanged(nameof(HasError));

    private void ApplyEditorSnapshot(TemplateEditorSnapshot snap)
    {
        EditTemplateId = snap.EditId;
        EditorName = snap.Name;
        EditorBasePreset = snap.BasePreset;

        EditorGroups.Clear();
        foreach (var g in snap.Groups)
        {
            EditorGroups.Add(g);
        }

        EnabledModules.Clear();
        foreach (var m in snap.EnabledModules)
        {
            EnabledModules.Add(m);
        }

        EditorRuleSets.Clear();
        foreach (var rs in snap.RuleSets)
        {
            EditorRuleSets.Add(rs);
        }

        EditorManualRules.Clear();
        foreach (var mr in snap.ManualRules)
        {
            EditorManualRules.Add(mr);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _shell.EngineEventDispatched -= OnEngineEventDispatched;
    }

    private void OnEngineEventDispatched(object? sender, EngineEvent ev)
    {
        if (ev is EngineEvent.StateChanged { Domain: StateDomain.Templates } && !IsEditorOpen)
        {
            RefreshList();
        }
    }
}
