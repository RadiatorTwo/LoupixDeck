using System.Collections.ObjectModel;
using System.Reflection;
using LoupixDeck.Controllers;
using LoupixDeck.Models;
using LoupixDeck.Registry;
using LoupixDeck.Services;
using LoupixDeck.Services.ActiveWindow;
using LoupixDeck.Services.AppSwitching;
using LoupixDeck.Services.Companion;
using LoupixDeck.Services.FolderNavigation;
using LoupixDeck.Services.Plugins;
using Newtonsoft.Json;

namespace LoupixDeck.AppSwitching.Tests;

public class AppSwitchingTests
{
    private static Workspace CreateWorkspace(string name, int touchPages = 3, int rotaryPages = 3,
        int leftPages = 0, int rightPages = 0, int wheelModes = 2, bool independentWheel = true)
    {
        Workspace ws = new()
        {
            Name = name,
            IndependentWheelPages = independentWheel
        };

        for (int i = 0; i < touchPages; i++)
        {
            TouchButtonPage page = new(12);
            page.WheelModes = Enumerable.Range(0, wheelModes).Select(_ => TouchButtonPage.NewWheelMode()).ToList();
            ws.TouchButtonPages.Add(page);
        }

        for (int i = 0; i < rotaryPages; i++)
            ws.RotaryButtonPages.Add(new RotaryButtonPage(6));

        for (int i = 0; i < leftPages; i++)
            ws.LeftRotaryButtonPages.Add(new RotaryButtonPage(3) { Side = RotarySide.Left });

        for (int i = 0; i < rightPages; i++)
            ws.RightRotaryButtonPages.Add(new RotaryButtonPage(3) { Side = RotarySide.Right });

        ws.WheelPages.WheelModes = Enumerable.Range(0, wheelModes).Select(_ => TouchButtonPage.NewWheelMode()).ToList();
        return ws;
    }

    private static CustomFolder CreateFolder(string name, int pages = 1, params CustomFolder[] children)
    {
        CustomFolder folder = new()
        {
            Name = name,
            Layout = new TouchButtonPage(12)
        };
        for (int i = 1; i < pages; i++)
            folder.ExtraPages.Add(new TouchButtonPage(12));
        foreach (CustomFolder child in children)
            folder.Children.Add(child);
        return folder;
    }

    private static Profile CreateProfile(string name, params Workspace[] workspaces)
    {
        Profile profile = new() { Name = name };
        foreach (Workspace ws in workspaces)
            profile.Workspaces.Add(ws);
        profile.HomeWorkspaceId = workspaces[0].Id;
        return profile;
    }

    private sealed class Harness
    {
        public LoupedeckConfig Config { get; }
        public IPageManager PageManager { get; }
        public IDeviceController Controller { get; }
        public WorkspaceActivationService Activation { get; }
        public AppSwitchingService Service { get; }
        public int ApplyActiveWorkspaceCalls { get; private set; }
        public int ReloadWheelCalls { get; private set; }
        public List<(int Index, bool Draw)> TouchPageCalls { get; } = [];

        /// <summary>While set, applying a workspace does not finish until this completes, like a
        /// deck that is still drawing.</summary>
        public TaskCompletionSource HoldWorkspaceApply { get; set; }

        public Harness(LoupedeckConfig config)
        {
            Config = config;
            ResolvedDevice device = new(DeviceRegistry.SupportedDevices[0], "TEST1");
            ICompanionCoordinator companions = Stub<ICompanionCoordinator>.Create((_, _) => null);
            ICompanionNavigation companionNav = Stub<ICompanionNavigation>.Create((_, _) => null);
            IFolderNavigationService folderNav = Stub<IFolderNavigationService>.Create((_, _) => null);

            PageManager = Stub<IPageManager>.Create((method, args) => HandlePageManager(method, args));
            Controller = Stub<IDeviceController>.Create((method, args) => HandleController(method, args));
            Activation = new WorkspaceActivationService(Config, Controller, companions, device);
            Service = new AppSwitchingService(
                new NoOpActiveWindowMonitor(),
                Config,
                PageManager,
                new ExclusiveModeService(),
                folderNav,
                Controller,
                Activation,
                companions,
                companionNav,
                device);

            // Mirror LoupedeckLiveSController startup on the initial workspace.
            ResetActiveWorkspace();
        }

        private void ResetActiveWorkspace()
        {
            Workspace ws = Config.ActiveWorkspace;
            if (ws == null) return;

            ws.SetFolderPath([]);
            ws.CurrentTouchPageIndex = Math.Clamp(ws.StartupTouchPageIndex, 0, Math.Max(0, ws.TouchButtonPages.Count - 1));
            ws.CurrentRotaryPageIndex = ws.RotaryButtonPages.Count > 0 ? 0 : -1;
            ws.CurrentLeftRotaryPageIndex = ws.LeftRotaryButtonPages.Count > 0 ? 0 : -1;
            ws.CurrentRightRotaryPageIndex = ws.RightRotaryButtonPages.Count > 0 ? 0 : -1;
            ws.WheelPages?.WheelModeIndex = 0;
            foreach (TouchButtonPage page in ws.TouchButtonPages)
                page.WheelModeIndex = 0;
        }

        private object HandleController(MethodInfo method, object[] args)
        {
            switch (method.Name)
            {
                case nameof(IDeviceController.IsDeviceOff):
                case "get_" + nameof(IDeviceController.IsDeviceOff):
                    return false;
                case nameof(IDeviceController.ApplyActiveProfileButtons):
                    return Task.CompletedTask;
                case nameof(IDeviceController.ApplyActiveWorkspace):
                    ApplyActiveWorkspaceCalls++;
                    ResetActiveWorkspace();
                    return HoldWorkspaceApply?.Task ?? Task.CompletedTask;
                case nameof(IDeviceController.ReloadWheel):
                    ReloadWheelCalls++;
                    return null;
                default:
                    return null;
            }
        }

        private object HandlePageManager(MethodInfo method, object[] args)
        {
            Workspace ws = Config.ActiveWorkspace;
            switch (method.Name)
            {
                case "get_" + nameof(IPageManager.TouchButtonPages):
                    return ws?.TouchButtonPages ?? new ObservableCollection<TouchButtonPage>();
                case "get_" + nameof(IPageManager.RotaryButtonPages):
                    return ws?.RotaryButtonPages ?? new ObservableCollection<RotaryButtonPage>();
                case "get_" + nameof(IPageManager.CurrentTouchButtonPage):
                    return ws?.CurrentTouchButtonPage;
                case "get_" + nameof(IPageManager.CurrentRotaryButtonPage):
                    return ws?.CurrentRotaryButtonPage;
                case nameof(IPageManager.GetRotaryPages):
                    return (RotarySide)args[0] switch
                    {
                        RotarySide.Left => ws?.LeftRotaryButtonPages ?? new ObservableCollection<RotaryButtonPage>(),
                        RotarySide.Right => ws?.RightRotaryButtonPages ?? new ObservableCollection<RotaryButtonPage>(),
                        _ => ws?.RotaryButtonPages ?? new ObservableCollection<RotaryButtonPage>()
                    };
                case nameof(IPageManager.GetCurrentRotaryPage):
                    return (RotarySide)args[0] switch
                    {
                        RotarySide.Left => ws?.CurrentLeftRotaryButtonPage,
                        RotarySide.Right => ws?.CurrentRightRotaryButtonPage,
                        _ => ws?.CurrentRotaryButtonPage
                    };
                case nameof(IPageManager.ApplyTouchPage):
                {
                    int idx = (int)args[0];
                    bool draw = args.Length > 2 ? (bool)args[2] : true;
                    TouchPageCalls.Add((idx, draw));
                    if (ws != null && ws.CurrentTouchPageIndex != idx && idx >= 0 && idx < ws.TouchButtonPages.Count)
                    {
                        ws.SetFolderPath([]);
                        ws.CurrentTouchPageIndex = idx;
                    }
                    return Task.CompletedTask;
                }
                case nameof(IPageManager.ApplyRotaryPage):
                {
                    if (ws == null) return null;
                    if (args[0] is RotarySide side)
                    {
                        int idx = (int)args[1];
                        if (side == RotarySide.Left) ws.CurrentLeftRotaryPageIndex = idx;
                        else if (side == RotarySide.Right) ws.CurrentRightRotaryPageIndex = idx;
                        else ws.CurrentRotaryPageIndex = idx;
                    }
                    else
                    {
                        ws.CurrentRotaryPageIndex = (int)args[0];
                    }
                    return null;
                }
                case nameof(IPageManager.SetFolderPath):
                {
                    if (ws == null) return Task.CompletedTask;
                    IReadOnlyList<Guid> ids = (IReadOnlyList<Guid>)args[0];
                    List<CustomFolder> path = [];
                    IEnumerable<CustomFolder> level = ws.Folders ?? [];
                    foreach (Guid id in ids ?? [])
                    {
                        CustomFolder next = level.FirstOrDefault(f => f?.Id == id)
                                            ?? ws.EnumerateFolders().FirstOrDefault(f => f.Id == id);
                        if (next == null || path.Contains(next)) break;
                        path.Add(next);
                        level = next.Children ?? [];
                    }
                    if (path.Count > 0 && !ws.FolderPath.Contains(path[^1]))
                        path[^1].CurrentPageIndex = 0;
                    ws.SetFolderPath(path);
                    return Task.CompletedTask;
                }
                case nameof(IPageManager.CloseFolders):
                    ws?.SetFolderPath([]);
                    return Task.CompletedTask;
                case nameof(IPageManager.GotoFolderPage):
                {
                    int idx = (int)args[0];
                    if (ws?.OpenFolder is { } open && idx >= 0 && idx < open.PageCount)
                        open.CurrentPageIndex = idx;
                    return Task.CompletedTask;
                }
                default:
                    return null;
            }
        }

        public Task Focus(string process, string title = "") =>
            Service.Evaluate(new ActiveWindowInfo { ProcessName = process, Title = title });
    }

    private class Stub<T> : DispatchProxy where T : class
    {
        private Func<MethodInfo, object[], object> _handler;

        public static T Create(Func<MethodInfo, object[], object> handler)
        {
            object proxy = Create<T, Stub<T>>();
            ((Stub<T>)proxy)._handler = handler;
            return (T)proxy;
        }

        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            object result = _handler?.Invoke(targetMethod, args);
            if (result != null) return result;
            if (targetMethod.ReturnType == typeof(Task)) return Task.CompletedTask;
            if (targetMethod.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void))
                return Activator.CreateInstance(targetMethod.ReturnType);
            return null;
        }
    }

    private static (LoupedeckConfig Config, Profile DefaultProfile, Profile Davinci, Workspace Edit, Workspace Color, CustomFolder Luts, CustomFolder Extra)
        BuildStandardConfig(NoMatchProfileBehavior noMatchBehavior, bool remember)
    {
        Workspace desktopHome = CreateWorkspace("Main", touchPages: 3, rotaryPages: 3);
        CustomFolder tools = CreateFolder("Tools", pages: 2);
        desktopHome.Folders.Add(tools);
        Profile defaultProfile = CreateProfile("Default", desktopHome);

        Workspace edit = CreateWorkspace("Edit", touchPages: 3, rotaryPages: 3);
        Workspace color = CreateWorkspace("Color", touchPages: 3, rotaryPages: 3);
        CustomFolder luts = CreateFolder("LUTs", pages: 3);
        CustomFolder extra = CreateFolder("Extra", pages: 2);
        color.Folders.Add(luts);
        color.Folders.Add(extra);
        Profile davinci = CreateProfile("DaVinci", edit, color);

        LoupedeckConfig config = new()
        {
            AppSwitchingEnabled = true,
            RememberProfileStateOnAutoSwitch = remember,
            NoMatchBehavior = noMatchBehavior,
            FallbackProfileId = noMatchBehavior == NoMatchProfileBehavior.FixedProfile ? defaultProfile.Id : null
        };
        config.Profiles.Clear();
        config.Profiles.Add(defaultProfile);
        config.Profiles.Add(davinci);
        config.ActiveProfileId = defaultProfile.Id;
        config.ActiveWorkspaceId = desktopHome.Id;

        config.ContextRules.Add(new ContextRule
        {
            ProcessName = "resolve",
            ActivateProfileId = davinci.Id
        });

        return (config, defaultProfile, davinci, edit, color, luts, extra);
    }

    [Fact]
    public async Task When_disabled_returning_to_profile_resets_to_home_and_startup_page()
    {
        var (config, defaultProfile, davinci, edit, color, luts, _) =
            BuildStandardConfig(NoMatchProfileBehavior.FixedProfile, remember: false);
        Harness h = new(config);

        await h.Focus("resolve");
        Assert.Equal(davinci.Id, config.ActiveProfileId);
        Assert.Equal(edit.Id, config.ActiveWorkspaceId);

        // User moves to Color workspace, touch page 2, rotary page 2, opens LUTs page 2, wheel mode 1.
        await h.Activation.ActivateWorkspace(color.Id, manual: false);
        await h.PageManager.ApplyTouchPage(2);
        h.PageManager.ApplyRotaryPage(2);
        await h.PageManager.SetFolderPath([luts.Id]);
        await h.PageManager.GotoFolderPage(1);
        color.WheelPages.WheelModeIndex = 1;

        // Leave to desktop -> FixedProfile switches to Default.
        await h.Focus("explorer");
        Assert.Equal(defaultProfile.Id, config.ActiveProfileId);

        // Return to DaVinci -> resets to Home (Edit), touch page 0, rotary page 0, no folder, wheel 0.
        await h.Focus("resolve");
        Assert.Equal(davinci.Id, config.ActiveProfileId);
        Assert.Equal(edit.Id, config.ActiveWorkspaceId);
        Assert.Equal(0, edit.CurrentTouchPageIndex);
        Assert.Equal(0, edit.CurrentRotaryPageIndex);
        Assert.False(edit.IsFolderOpen);
        Assert.Equal(0, edit.WheelPages.WheelModeIndex);
    }

    [Fact]
    public async Task FixedProfile_remembers_workspace_pages_folder_and_wheel_for_both_profiles()
    {
        var (config, defaultProfile, davinci, _, color, luts, _) =
            BuildStandardConfig(NoMatchProfileBehavior.FixedProfile, remember: true);
        Workspace desktopHome = defaultProfile.HomeWorkspace;
        Harness h = new(config);

        // User is on Default page 2 before launching DaVinci.
        await h.PageManager.ApplyTouchPage(1);
        h.PageManager.ApplyRotaryPage(2);

        // Switch to DaVinci and move to Color workspace, touch page 2, rotary page 1, LUTs page 3, wheel mode 1.
        await h.Focus("resolve");
        await h.Activation.ActivateWorkspace(color.Id, manual: false);
        await h.PageManager.ApplyTouchPage(2);
        h.PageManager.ApplyRotaryPage(1);
        await h.PageManager.SetFolderPath([luts.Id]);
        await h.PageManager.GotoFolderPage(2);
        color.WheelPages.WheelModeIndex = 1;

        int applyCallsBeforeReturn = h.ApplyActiveWorkspaceCalls;

        // Leave to desktop -> Default restores its page 2 and rotary page 2 in one workspace apply.
        await h.Focus("explorer");
        Assert.Equal(defaultProfile.Id, config.ActiveProfileId);
        Assert.Equal(desktopHome.Id, config.ActiveWorkspaceId);
        Assert.Equal(1, desktopHome.CurrentTouchPageIndex);
        Assert.Equal(2, desktopHome.CurrentRotaryPageIndex);
        Assert.Equal(applyCallsBeforeReturn + 1, h.ApplyActiveWorkspaceCalls);

        // Return to DaVinci -> restores Color workspace in one workspace apply, plus page, folder, page inside folder, rotary & wheel!
        h.TouchPageCalls.Clear();
        await h.Focus("resolve");
        Assert.Equal(davinci.Id, config.ActiveProfileId);
        Assert.Equal(color.Id, config.ActiveWorkspaceId);
        Assert.Equal(applyCallsBeforeReturn + 2, h.ApplyActiveWorkspaceCalls);
        Assert.Equal(2, color.CurrentTouchPageIndex);
        Assert.Contains((2, false), h.TouchPageCalls);
        Assert.Equal(1, color.CurrentRotaryPageIndex);
        Assert.True(color.IsFolderOpen);
        Assert.Equal([luts.Id], color.FolderPath.Select(f => f.Id).ToArray());
        Assert.Equal(2, luts.CurrentPageIndex);
        Assert.Equal(1, color.WheelPages.WheelModeIndex);
        Assert.True(h.ReloadWheelCalls >= 1);
    }

    [Fact]
    public async Task RestorePrevious_remembers_both_previous_and_matched_profile_including_folders()
    {
        var (config, defaultProfile, davinci, _, color, luts, _) =
            BuildStandardConfig(NoMatchProfileBehavior.RestorePrevious, remember: true);
        Workspace desktopHome = defaultProfile.HomeWorkspace;
        CustomFolder tools = desktopHome.Folders[0];
        Harness h = new(config);

        // Start on Default page 2 inside Tools folder page 2.
        await h.PageManager.ApplyTouchPage(1);
        await h.PageManager.SetFolderPath([tools.Id]);
        await h.PageManager.GotoFolderPage(1);

        // Switch to DaVinci, navigate to Color, page 2, LUTs page 2.
        await h.Focus("resolve");
        await h.Activation.ActivateWorkspace(color.Id, manual: false);
        await h.PageManager.ApplyTouchPage(2);
        await h.PageManager.SetFolderPath([luts.Id]);
        await h.PageManager.GotoFolderPage(1);

        // Leave to desktop -> restores Default's underlying page 2 AND Tools folder page 2.
        await h.Focus("explorer");
        Assert.Equal(defaultProfile.Id, config.ActiveProfileId);
        Assert.Equal(1, desktopHome.CurrentTouchPageIndex);
        Assert.True(desktopHome.IsFolderOpen);
        Assert.Equal([tools.Id], desktopHome.FolderPath.Select(f => f.Id).ToArray());
        Assert.Equal(1, tools.CurrentPageIndex);

        // Return to DaVinci -> restores Color, page 2, LUTs page 2.
        await h.Focus("resolve");
        Assert.Equal(davinci.Id, config.ActiveProfileId);
        Assert.Equal(color.Id, config.ActiveWorkspaceId);
        Assert.Equal(2, color.CurrentTouchPageIndex);
        Assert.Equal([luts.Id], color.FolderPath.Select(f => f.Id).ToArray());
        Assert.Equal(1, luts.CurrentPageIndex);
    }

    [Fact]
    public async Task Cross_branch_pushed_folder_path_is_restored()
    {
        var (config, _, _, _, color, luts, extra) =
            BuildStandardConfig(NoMatchProfileBehavior.FixedProfile, remember: true);
        Harness h = new(config);

        await h.Focus("resolve");
        await h.Activation.ActivateWorkspace(color.Id, manual: false);
        // Simulate pushing sibling top-level folder Extra from inside LUTs.
        await h.PageManager.SetFolderPath([luts.Id, extra.Id]);
        await h.PageManager.GotoFolderPage(1);

        await h.Focus("explorer");
        await h.Focus("resolve");

        Assert.Equal([luts.Id, extra.Id], color.FolderPath.Select(f => f.Id).ToArray());
        Assert.Equal(1, extra.CurrentPageIndex);
    }

    [Fact]
    public async Task Explicit_rule_workspace_and_touch_page_win_over_remembered_state()
    {
        var (config, _, davinci, edit, color, luts, _) =
            BuildStandardConfig(NoMatchProfileBehavior.FixedProfile, remember: true);
        config.ContextRules[0].ActivateWorkspaceId = edit.Id;
        config.ContextRules[0].TouchPageId = edit.TouchButtonPages[1].Id;
        Harness h = new(config);

        await h.Focus("resolve");
        Assert.Equal(edit.Id, config.ActiveWorkspaceId);
        Assert.Equal(1, edit.CurrentTouchPageIndex);

        // User moves to rotary page 2 in Edit, then switches to Color and opens LUTs.
        h.PageManager.ApplyRotaryPage(2);
        await h.Activation.ActivateWorkspace(color.Id, manual: false);
        await h.PageManager.SetFolderPath([luts.Id]);

        await h.Focus("explorer");
        await h.Focus("resolve");

        // Explicit workspace (Edit) and touch page (index 1) from rule win; no folder opened over it.
        Assert.Equal(davinci.Id, config.ActiveProfileId);
        Assert.Equal(edit.Id, config.ActiveWorkspaceId);
        Assert.Equal(1, edit.CurrentTouchPageIndex);
        Assert.False(edit.IsFolderOpen);
    }

    [Fact]
    public async Task Deleted_workspace_page_and_folder_fall_back_safely()
    {
        var (config, _, davinci, edit, color, luts, _) =
            BuildStandardConfig(NoMatchProfileBehavior.FixedProfile, remember: true);
        CustomFolder child = CreateFolder("Child", pages: 2);
        luts.Children.Add(child);
        Harness h = new(config);

        // Visit Color -> page 2 -> LUTs/Child page 2.
        await h.Focus("resolve");
        await h.Activation.ActivateWorkspace(color.Id, manual: false);
        await h.PageManager.ApplyTouchPage(2);
        await h.PageManager.SetFolderPath([luts.Id, child.Id]);
        await h.PageManager.GotoFolderPage(1);

        // Leave to desktop, then delete Child folder and touch page 2.
        await h.Focus("explorer");
        luts.Children.Remove(child);
        color.TouchButtonPages.RemoveAt(2);

        // Return to DaVinci -> falls back to startup touch page 0, stops folder path at LUTs page 0 (does NOT apply Child's page index 1 to LUTs!).
        await h.Focus("resolve");
        Assert.Equal(color.Id, config.ActiveWorkspaceId);
        Assert.Equal(0, color.CurrentTouchPageIndex);
        Assert.Equal([luts.Id], color.FolderPath.Select(f => f.Id).ToArray());
        Assert.Equal(0, luts.CurrentPageIndex);

        // Leave to desktop, then delete Color workspace altogether -> falls back cleanly to Home (Edit).
        await h.Focus("explorer");
        davinci.Workspaces.Remove(color);

        await h.Focus("resolve");
        Assert.Equal(edit.Id, config.ActiveWorkspaceId);
    }

    [Fact]
    public async Task Side_strip_rotary_pages_are_remembered()
    {
        Workspace desktopHome = CreateWorkspace("Main", touchPages: 2, rotaryPages: 0, leftPages: 3, rightPages: 3);
        Workspace davinciHome = CreateWorkspace("Edit", touchPages: 2, rotaryPages: 0, leftPages: 3, rightPages: 3);
        Profile defaultProfile = CreateProfile("Default", desktopHome);
        Profile davinci = CreateProfile("DaVinci", davinciHome);

        LoupedeckConfig config = new()
        {
            AppSwitchingEnabled = true,
            RememberProfileStateOnAutoSwitch = true,
            NoMatchBehavior = NoMatchProfileBehavior.FixedProfile,
            FallbackProfileId = defaultProfile.Id
        };
        config.Profiles.Clear();
        config.Profiles.Add(defaultProfile);
        config.Profiles.Add(davinci);
        config.ActiveProfileId = defaultProfile.Id;
        config.ActiveWorkspaceId = desktopHome.Id;
        config.ContextRules.Add(new ContextRule { ProcessName = "resolve", ActivateProfileId = davinci.Id });

        Harness h = new(config);

        await h.Focus("resolve");
        h.PageManager.ApplyRotaryPage(RotarySide.Left, 2);
        h.PageManager.ApplyRotaryPage(RotarySide.Right, 1);

        await h.Focus("explorer");
        await h.Focus("resolve");

        Assert.Equal(2, davinciHome.CurrentLeftRotaryPageIndex);
        Assert.Equal(1, davinciHome.CurrentRightRotaryPageIndex);
    }

    [Fact]
    public async Task Same_app_refocus_does_not_disturb_current_workspace_page_or_folder()
    {
        var (config, _, davinci, _, color, luts, _) =
            BuildStandardConfig(NoMatchProfileBehavior.FixedProfile, remember: true);
        Harness h = new(config);

        await h.Focus("resolve", "DaVinci Resolve - Main");
        await h.Activation.ActivateWorkspace(color.Id, manual: false);
        await h.PageManager.ApplyTouchPage(2);
        await h.PageManager.SetFolderPath([luts.Id]);
        await h.PageManager.GotoFolderPage(1);

        int calls = h.ApplyActiveWorkspaceCalls;
        await h.Focus("resolve", "DaVinci Resolve - Media Pool");

        Assert.Equal(davinci.Id, config.ActiveProfileId);
        Assert.Equal(color.Id, config.ActiveWorkspaceId);
        Assert.Equal(calls, h.ApplyActiveWorkspaceCalls);
        Assert.Equal(2, color.CurrentTouchPageIndex);
        Assert.Equal([luts.Id], color.FolderPath.Select(f => f.Id).ToArray());
        Assert.Equal(1, luts.CurrentPageIndex);
    }

    [Fact]
    public async Task Manual_profile_switch_still_opens_home_while_auto_switch_restores()
    {
        var (config, defaultProfile, davinci, edit, color, luts, _) =
            BuildStandardConfig(NoMatchProfileBehavior.FixedProfile, remember: true);
        Harness h = new(config);

        await h.Focus("resolve");
        await h.Activation.ActivateWorkspace(color.Id, manual: false);
        await h.PageManager.ApplyTouchPage(2);
        await h.PageManager.SetFolderPath([luts.Id]);

        // Leave to desktop, then switch to DaVinci manually -> opens Home (Edit), not Color.
        await h.Focus("explorer");
        await h.Activation.ActivateProfile(davinci.Id, manual: true);
        Assert.Equal(edit.Id, config.ActiveWorkspaceId);
        Assert.Equal(0, edit.CurrentTouchPageIndex);
        Assert.False(edit.IsFolderOpen);
    }

    [Fact]
    public async Task When_disabled_leaving_an_app_keeps_the_folder_and_wheel_mode_set_inside_it()
    {
        var (config, defaultProfile, _, _, _, _, _) =
            BuildStandardConfig(NoMatchProfileBehavior.RestorePrevious, remember: false);
        Workspace desktopHome = defaultProfile.HomeWorkspace;
        CustomFolder tools = desktopHome.Folders[0];
        // The rule names the profile that is active already, so it switches nothing.
        config.ContextRules[0].ActivateProfileId = defaultProfile.Id;
        Harness h = new(config);

        await h.Focus("resolve");
        await h.PageManager.SetFolderPath([tools.Id]);
        desktopHome.WheelPages.WheelModeIndex = 1;

        await h.Focus("explorer");

        Assert.Equal([tools.Id], desktopHome.FolderPath.Select(f => f.Id).ToArray());
        Assert.Equal(1, desktopHome.WheelPages.WheelModeIndex);
        Assert.Equal(0, h.ReloadWheelCalls);
    }

    [Fact]
    public async Task Process_start_rule_is_undone_after_the_wheel_mode_changed()
    {
        var (config, defaultProfile, _, _, _, _, _) =
            BuildStandardConfig(NoMatchProfileBehavior.RestorePrevious, remember: false);
        Workspace desktopHome = defaultProfile.HomeWorkspace;
        ContextRule rule = config.ContextRules[0];
        rule.ActivateProfileId = null;
        rule.TouchPageId = desktopHome.TouchButtonPages[2].Id;
        rule.ActivateOnProcessStart = true;
        Harness h = new(config);

        // The app starts in the background and its rule opens page 3.
        await h.Service.ApplyStartedRule(rule);
        Assert.Equal(2, desktopHome.CurrentTouchPageIndex);

        // Turning the wheel to another mode is not leaving the page the rule opened.
        desktopHome.WheelPages.WheelModeIndex = 1;

        await h.Focus("resolve");
        await h.Focus("explorer");

        Assert.Equal(0, desktopHome.CurrentTouchPageIndex);
    }

    [Fact]
    public async Task Rule_pages_without_a_workspace_open_home_and_not_the_remembered_workspace()
    {
        var (config, _, davinci, edit, color, _, _) =
            BuildStandardConfig(NoMatchProfileBehavior.FixedProfile, remember: true);
        // No workspace on the rule: its page is one of the home workspace (Edit).
        config.ContextRules[0].TouchPageId = edit.TouchButtonPages[1].Id;
        config.ContextRules[0].TouchPageIndex = 1;
        Harness h = new(config);

        await h.Focus("resolve");
        Assert.Equal(edit.Id, config.ActiveWorkspaceId);
        Assert.Equal(1, edit.CurrentTouchPageIndex);

        await h.Activation.ActivateWorkspace(color.Id, manual: false);
        await h.PageManager.ApplyTouchPage(2);

        await h.Focus("explorer");
        await h.Focus("resolve");

        Assert.Equal(davinci.Id, config.ActiveProfileId);
        Assert.Equal(edit.Id, config.ActiveWorkspaceId);
        Assert.Equal(1, edit.CurrentTouchPageIndex);
    }

    [Fact]
    public async Task Leaving_an_app_while_the_deck_still_switches_to_it_keeps_its_remembered_state()
    {
        var (config, defaultProfile, davinci, _, color, luts, _) =
            BuildStandardConfig(NoMatchProfileBehavior.FixedProfile, remember: true);
        Harness h = new(config);

        await h.Focus("resolve");
        await h.Activation.ActivateWorkspace(color.Id, manual: false);
        await h.PageManager.ApplyTouchPage(2);
        await h.PageManager.SetFolderPath([luts.Id]);
        await h.Focus("explorer");

        // Back to DaVinci, and away again before the deck has finished drawing it.
        h.HoldWorkspaceApply = new TaskCompletionSource();
        Task toDavinci = h.Focus("resolve");
        Task away = h.Focus("explorer");
        Assert.False(toDavinci.IsCompleted);

        TaskCompletionSource hold = h.HoldWorkspaceApply;
        h.HoldWorkspaceApply = null;
        hold.SetResult();
        await Task.WhenAll(toDavinci, away);
        Assert.Equal(defaultProfile.Id, config.ActiveProfileId);

        await h.Focus("resolve");

        Assert.Equal(davinci.Id, config.ActiveProfileId);
        Assert.Equal(color.Id, config.ActiveWorkspaceId);
        Assert.Equal(2, color.CurrentTouchPageIndex);
        Assert.Equal([luts.Id], color.FolderPath.Select(f => f.Id).ToArray());
    }

    [Fact]
    public void Config_json_defaults_toggle_off_and_omits_when_false()
    {
        LoupedeckConfig loaded = JsonConvert.DeserializeObject<LoupedeckConfig>("{}");
        Assert.False(loaded.RememberProfileStateOnAutoSwitch);

        string jsonOff = JsonConvert.SerializeObject(loaded);
        Assert.DoesNotContain(nameof(LoupedeckConfig.RememberProfileStateOnAutoSwitch), jsonOff);

        loaded.RememberProfileStateOnAutoSwitch = true;
        string jsonOn = JsonConvert.SerializeObject(loaded);
        Assert.Contains(nameof(LoupedeckConfig.RememberProfileStateOnAutoSwitch), jsonOn);

        LoupedeckConfig roundTripped = JsonConvert.DeserializeObject<LoupedeckConfig>(jsonOn);
        Assert.True(roundTripped.RememberProfileStateOnAutoSwitch);
    }
}
