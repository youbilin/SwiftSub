using SwiftSub.Native;
using SwiftSub.Native.Models;
using SwiftSub.ViewModels;
using SwiftSub.ViewModels.Configs;
using SwiftSub.ViewModels.Generator;
using SwiftSub.ViewModels.Services;
using SwiftSub.ViewModels.Settings;
using Xunit;

namespace SwiftSub.Tests;

/// <summary>
/// M4 real-DLL ViewModel integration tests covering ConfigsLibraryViewModel,
/// SavedConfigEditorViewModel (32-step Undo/Redo, external conflict, sing-box export, revisions),
/// and TemplatesViewModel (independent template editor CRUD &amp; apply).
/// </summary>
public sealed class M4ConfigsAndTemplatesTests
{
    private static string CreateTempDir(string tag)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"swiftsub-m4-{tag}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryCleanup(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void ConfigsLibrary_And_SavedEditor_EndToEnd_UndoRedo_Conflict_Singbox_Rollback()
    {
        var dataDir = CreateTempDir("configs");
        try
        {
            var yamlPath = Path.Combine(dataDir, "sample.yaml");
            File.WriteAllText(yamlPath, """
                mixed-port: 7890
                allow-lan: false
                mode: rule
                log-level: info
                proxies:
                  - name: HK-A
                    type: trojan
                    server: hka.example.com
                    port: 443
                    password: pw1
                  - name: JP-A
                    type: trojan
                    server: jpa.example.com
                    port: 443
                    password: pw2
                proxy-groups:
                  - name: PROXY
                    type: select
                    proxies:
                      - HK-A
                      - JP-A
                rules:
                  - DOMAIN-SUFFIX,example.org,PROXY
                  - MATCH,PROXY
                """);

            using var engine = new RustEngineClient();
            var clipboard = new NullClipboardService();
            using var shell = new MainShellViewModel(engine, new ImmediateDispatcherService(), new NullThemeService());
            shell.StartEngine(new EngineBootOptions(dataDir, Path.Combine(dataDir, "swiftsub.exe"), false, "2.0.0-m4"));

            using var generator = new GeneratorViewModel(engine, shell, clipboard);
            generator.InitializeFromEngine();

            using var library = new ConfigsLibraryViewModel(engine, shell, generator, clipboard);
            using var editor = new SavedConfigEditorViewModel(engine, shell, clipboard);
            library.Refresh();

            // Import YAML file
            var imported = library.ImportYamlFile(yamlPath, "M4 独立配置");
            Assert.NotNull(imported);
            Assert.False(imported.IsGenerated);
            Assert.Single(library.Configs);

            // Smart routing: YAML config routes to SavedVisualEditor
            OpenSavedConfigResult? routedEvent = null;
            library.OpenSavedEditorRequested += (_, r) => routedEvent = r;
            var openRes = library.OpenConfigForEdit(imported.Id);
            Assert.NotNull(openRes);
            Assert.Equal(OpenSavedConfigRoute.SavedVisualEditor, openRes.Route);
            Assert.NotNull(routedEvent);

            // Load editor session & perform multiple mutations + Undo/Redo
            editor.LoadActiveSession();
            Assert.Equal("M4 独立配置", editor.Name);
            Assert.Equal(2, editor.AllNodes.Count);
            Assert.True(editor.HasAnyNodes);
            Assert.True(editor.HasFilteredNodes);

            // Creating a new group pre-selects ExpandedGroupName BEFORE SnapshotApplied fires so UI renders it expanded
            string? expandedDuringSnapshot = null;
            editor.SnapshotApplied += (_, _) => expandedDuringSnapshot = editor.ExpandedGroupName;
            editor.NewGroupName = "流媒体专线";
            editor.AddGroup();
            Assert.Equal("流媒体专线", editor.ExpandedGroupName);
            Assert.Equal("流媒体专线", expandedDuringSnapshot);

            Assert.True(editor.Mutate(new SavedEditorAction.AddRule("DOMAIN-SUFFIX,m4-one.test,PROXY")));
            Assert.True(editor.Mutate(new SavedEditorAction.AddRule("DOMAIN-SUFFIX,m4-two.test,PROXY")));
            Assert.True(editor.CanUndo);
            Assert.Contains(editor.Rules, r => r.Contains("m4-two.test", StringComparison.Ordinal));

            editor.Undo();
            Assert.True(editor.CanRedo);
            Assert.DoesNotContain(editor.Rules, r => r.Contains("m4-two.test", StringComparison.Ordinal));

            editor.Redo();
            Assert.Contains(editor.Rules, r => r.Contains("m4-two.test", StringComparison.Ordinal));

            // Virtualized ActiveRuleRows filtering & layered Esc dismissal
            Assert.Equal(editor.Rules.Count, editor.ActiveRuleRows.Count);
            editor.RuleSearchQuery = "m4-two";
            Assert.Single(editor.ActiveRuleRows);
            Assert.Equal("m4-two.test", editor.ActiveRuleRows[0].Line.Split(',')[1]);
            Assert.Contains("匹配 1/", editor.RuleMatchSummary, StringComparison.Ordinal);

            // Esc dismisses ExpandedGroupName first, then RuleSearchQuery
            Assert.Equal("流媒体专线", editor.ExpandedGroupName);
            Assert.True(editor.TryDismissInlineOverlay());
            Assert.Null(editor.ExpandedGroupName);
            Assert.True(editor.TryDismissInlineOverlay());
            Assert.Equal(string.Empty, editor.RuleSearchQuery);
            Assert.Equal(editor.Rules.Count, editor.ActiveRuleRows.Count);

            // Save v2, then simulate external disk modification -> conflict -> reload -> overwrite save
            Assert.True(editor.Save(saveAsNew: false, newName: null, acceptExternal: false));

            var diskYaml = Path.Combine(dataDir, "configs", $"{imported.Id}.yaml");
            File.AppendAllText(diskYaml, "\n# external-change-marker\n");
            Assert.True(editor.Mutate(new SavedEditorAction.AddRule("DOMAIN-SUFFIX,m4-conflict.test,PROXY")));

            Assert.False(editor.Save(saveAsNew: false, newName: null, acceptExternal: false));
            Assert.True(editor.ExternalChange);

            // Overwrite save resolves external conflict cleanly
            Assert.True(editor.Save(saveAsNew: false, newName: null, acceptExternal: true));
            Assert.False(editor.ExternalChange);

            // Save copy creates a distinct saved config
            Assert.True(editor.Save(saveAsNew: true, newName: "M4 独立配置 副本", acceptExternal: false));
            library.Refresh();
            Assert.Equal(2, library.Configs.Count);

            // Export sing-box JSON
            var singboxOut = Path.Combine(dataDir, "m4-export.json");
            var singboxJson = editor.ExportSingboxJson(singboxOut);
            Assert.Contains("\"outbounds\"", singboxJson, StringComparison.Ordinal);
            Assert.True(File.Exists(singboxOut));

            // Revision history & rollback
            var revs = library.ListRevisions(imported.Id);
            Assert.NotEmpty(revs);
            var rolledBack = library.RollbackRevision(imported.Id, revs[^1].Id);
            Assert.NotNull(rolledBack);
            Assert.Equal(imported.Id, rolledBack.Id);

            // Rotate token & delete config
            var rotated = library.RotateToken(imported.Id);
            Assert.NotNull(rotated);
            Assert.NotEqual(imported.Id, rotated.Id);

            library.DeleteConfig(rotated.Id);
            Assert.Single(library.Configs);

            shell.PrepareCloseAndShutdown();
        }
        finally
        {
            TryCleanup(dataDir);
        }
    }

    [Fact]
    public void TemplatesViewModel_IndependentAccordionEditor_CreateMutateSaveApplyDelete()
    {
        var dataDir = CreateTempDir("templates");
        try
        {
            using var engine = new RustEngineClient();
            var clipboard = new NullClipboardService();
            using var shell = new MainShellViewModel(engine, new ImmediateDispatcherService(), new NullThemeService());
            shell.StartEngine(new EngineBootOptions(dataDir, Path.Combine(dataDir, "swiftsub.exe"), false, "2.0.0-m4"));

            using var generator = new GeneratorViewModel(engine, shell, clipboard);
            generator.InitializeFromEngine();

            using var templates = new TemplatesViewModel(engine, shell, generator);
            templates.RefreshList();
            Assert.Equal(3, templates.Builtins.Count);
            Assert.Empty(templates.CustomTemplates);

            // Open independent template editor from Standard preset
            templates.OpenCopyPresetEditor(Preset.Standard, "M4 研发模板");
            Assert.True(templates.IsEditorOpen);
            Assert.Equal("M4 研发模板", templates.EditorName);

            // Create group + add manual rule + toggle builtin module
            templates.NewGroupName = "代码托管";
            templates.NewGroupKind = GroupKind.Select;
            templates.CreateEditorGroup();
            Assert.Contains(templates.EditorGroups, g => g.Name == "代码托管");

            Assert.True(templates.MutateEditor(new TemplateEditorAction.UpsertManualRule(null, "代码托管", "DOMAIN-SUFFIX,gitlab.com,代码托管")));
            Assert.Contains(templates.ManualRulesForGroup("代码托管"), r => r.Line.Contains("gitlab.com", StringComparison.Ordinal));

            // Layered Esc closes expanded group first, then closes editor on second Esc
            Assert.Equal("代码托管", templates.ExpandedGroupName);
            Assert.True(templates.TryDismissOverlay());
            Assert.Null(templates.ExpandedGroupName);
            Assert.True(templates.IsEditorOpen);

            // Save custom template
            var savedId = templates.SaveEditor();
            Assert.NotNull(savedId);
            Assert.False(templates.IsEditorOpen);
            Assert.Contains(templates.CustomTemplates, t => t.Id == savedId.Value && t.Name == "M4 研发模板");

            // Apply custom template -> reflected in GeneratorViewModel
            templates.ApplyCustomTemplate(savedId.Value);
            Assert.Contains(generator.PolicyGroups, g => g.Name == "代码托管");

            // Delete custom template
            templates.DeleteCustomTemplate(savedId.Value);
            Assert.Empty(templates.CustomTemplates);

            shell.PrepareCloseAndShutdown();
        }
        finally
        {
            TryCleanup(dataDir);
        }
    }
}
