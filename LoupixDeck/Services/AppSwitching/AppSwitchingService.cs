using System.Diagnostics;
using Avalonia.Threading;
using LoupixDeck.Controllers;
using LoupixDeck.Models;
using LoupixDeck.Models.Companion;
using LoupixDeck.Registry;
using LoupixDeck.Services.ActiveWindow;
using LoupixDeck.Services.Companion;
using LoupixDeck.Services.FolderNavigation;
using LoupixDeck.Services.Plugins;
using LoupixDeck.Utils;

namespace LoupixDeck.Services.AppSwitching;

/// <summary>
/// Context engine (issue #132): maps the foreground window — and process starts — to profiles and
/// workspaces. On a foreground change it picks the highest-priority matching <see cref="ContextRule"/>
/// and activates its profile/workspace (optionally jumping to a page); when no rule matches the
/// configured <see cref="NoMatchProfileBehavior"/> decides whether the active profile stays, returns
/// to what it was before a rule took over, or switches to a fixed fallback. A manual profile/workspace
/// selection pins the choice until the foreground app changes. Legacy <see cref="AppPageBinding"/>s
/// are folded into rules at start so pre-#132 configs behave identically.
///
/// Runs on the UI thread: the monitor event is marshalled in and debounced ~200ms (so a burst of
/// Alt-Tabs only evaluates the window that sticks). Switching is skipped while another owner holds
/// the screen (device off / folder / exclusive mode).
/// </summary>
public sealed class AppSwitchingService : IAppSwitchingService
{
    private const int DebounceMs = 200;
    private const int ProcessPollMs = 3000;

    private readonly IActiveWindowMonitor _monitor;
    private readonly LoupedeckConfig _config;
    private readonly IPageManager _pageManager;
    private readonly IExclusiveModeService _exclusiveMode;
    private readonly IFolderNavigationService _folderNav;
    private readonly IDeviceController _deviceController;
    private readonly IWorkspaceActivationService _activation;

    private DispatcherTimer _debounceTimer;
    private DispatcherTimer _processTimer;
    private ActiveWindowInfo _pending;
    private bool _started;

    // Manual-override pin: a user-initiated activation suspends auto-switching until the foreground
    // app changes away from the one that was active when the manual choice was made.
    private bool _manualOverride;
    private string _manualOverrideProcess;
    private string _lastForegroundProcess = string.Empty;

    // Restore-on-exit (NoMatchProfileBehavior.RestorePrevious): what the deck showed before a rule
    // first took over, and whether we are currently inside a rule-matched app.
    private ShownPages _previous;
    private bool _inMatchedApp;

    // What the deck showed before and after a process-start rule switched it, and the process of that
    // rule. Kept until a matched app gets the focus or the process ends. _afterStart is null while the
    // rule is still being applied.
    private ShownPages _beforeStart;
    private ShownPages _afterStart;
    private string _startedProcess;

    // Process-start detection: the set of rule-relevant process names seen running at the last poll.
    private HashSet<string> _runningProcesses = new(StringComparer.OrdinalIgnoreCase);

    // Session memory for RememberProfileStateOnAutoSwitch: last active workspace per profile
    // and last shown pages, custom folder and wheel mode per workspace. Read and written under
    // _memoryGate: a manual switch from a deck key remembers on a pool thread while rules are
    // evaluated on the UI thread.
    private readonly Lock _memoryGate = new();
    private readonly Dictionary<Guid, Guid> _lastWorkspaceByProfile = [];
    private readonly Dictionary<Guid, ShownPages> _lastStateByWorkspace = [];

    // Switches of this service that have not finished yet, see BeginSwitch. Guarded by _memoryGate.
    private int _switchesInFlight;

    private readonly ICompanionCoordinator _companions;
    private readonly ICompanionNavigation _companionNavigation;
    private readonly string _deviceKey;

    public AppSwitchingService(
        IActiveWindowMonitor monitor,
        LoupedeckConfig config,
        IPageManager pageManager,
        IExclusiveModeService exclusiveMode,
        IFolderNavigationService folderNav,
        IDeviceController deviceController,
        IWorkspaceActivationService activation,
        ICompanionCoordinator companions,
        ICompanionNavigation companionNavigation,
        ResolvedDevice device)
    {
        _monitor = monitor;
        _config = config;
        _pageManager = pageManager;
        _exclusiveMode = exclusiveMode;
        _folderNav = folderNav;
        _deviceController = deviceController;
        _activation = activation;
        _companions = companions;
        _companionNavigation = companionNavigation;
        _deviceKey = device.ScopeKey;
    }

    public void Start()
    {
        if (_started) return;
        _started = true;

        FoldInLegacyBindings();

        _debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(DebounceMs) };
        _debounceTimer.Tick += OnDebounceTick;

        // Seed the running set so already-running apps do not count as "just started" at launch.
        _runningProcesses = SnapshotRelevantProcesses();
        _processTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ProcessPollMs) };
        _processTimer.Tick += OnProcessPollTick;
        _processTimer.Start();

        // A manual (command/button/UI) activation pins the current app until the foreground changes.
        _activation.ManualActivation += OnManualActivation;

        _monitor.ActiveWindowChanged += OnActiveWindowChanged;
        _monitor.StartMonitoring();
    }

    /// <summary>
    /// Projects legacy <see cref="AppPageBinding"/>s into <see cref="ContextRule"/>s once, when no
    /// rules exist yet, so a pre-#132 config keeps switching. Each binding targets the active
    /// profile's home workspace and carries its old page indices; list order is preserved as
    /// descending priority (earlier binding wins, matching the old first-match-wins semantics).
    /// </summary>
    private void FoldInLegacyBindings()
    {
        if (_config.ContextRules.Count > 0 || _config.AppPageBindings.Count == 0)
            return;

        var profileId = _config.ActiveProfile?.Id;
        var homeId = _config.ActiveProfile?.HomeWorkspace?.Id;

        var priority = _config.AppPageBindings.Count;
        foreach (var binding in _config.AppPageBindings)
        {
            _config.ContextRules.Add(new ContextRule
            {
                ProcessName = binding.ProcessName,
                TitleContains = binding.TitleContains,
                ActivateProfileId = profileId,
                ActivateWorkspaceId = homeId,
                TouchPageIndex = binding.TouchPageIndex,
                RotaryPageIndex = binding.RotaryPageIndex,
                Priority = priority--
            });
        }
    }

    private void OnManualActivation()
    {
        RememberCurrentState();
        _manualOverride = true;
        _manualOverrideProcess = _lastForegroundProcess;
    }

    private void OnActiveWindowChanged(object sender, ActiveWindowInfo info)
    {
        // The Windows hook fires on the UI thread already; the Linux monitor fires on a background
        // reader thread. Marshal unconditionally to be safe.
        Dispatcher.UIThread.Post(() =>
        {
            _pending = info;
            _debounceTimer.Stop();
            _debounceTimer.Start();
        });
    }

    private void OnDebounceTick(object sender, EventArgs e)
    {
        _debounceTimer.Stop();
        var info = _pending;
        if (info == null) return;
        _ = Evaluate(info);
    }

    internal async Task Evaluate(ActiveWindowInfo info)
    {
        try
        {
            if (!_config.AppSwitchingEnabled) return;

            // On a companion the master owns the context: local context switching is off.
            if (_companions.IsCompanion(_deviceKey)) return;

            // Skip while something else owns the screen (device off / folder / exclusive mode).
            if (_exclusiveMode.IsActive || _folderNav.IsActive || _deviceController.IsDeviceOff)
                return;

            // Startup race: pages may not be loaded yet.
            if (_pageManager.TouchButtonPages.Count == 0) return;

            var process = ContextRuleMatcher.Normalize(info.ProcessName);

            // Manual override holds until the foreground app changes away from the pinned one.
            if (_manualOverride)
            {
                if (string.Equals(process, _manualOverrideProcess, StringComparison.OrdinalIgnoreCase))
                    return;
                _manualOverride = false;
            }

            _lastForegroundProcess = process;

            var match = ContextRuleMatcher.MatchBest(_config.ContextRules, process, info.Title ?? string.Empty);
            if (match != null)
            {
                // Remember what to restore to the first time a rule takes over.
                if (!_inMatchedApp)
                {
                    _previous = ShownBeforeRules();
                    _inMatchedApp = true;
                    ForgetStartedRule();
                }

                await ApplyRule(match);
            }
            else
            {
                await ApplyNoMatch();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AppSwitch] evaluate failed: {ex.Message}");
        }
    }

    /// <summary>Applies the configured <see cref="NoMatchProfileBehavior"/> when leaving all
    /// rule-matched apps, then the legacy no-match fallback page (so migrated single-profile configs
    /// still jump to their configured fallback page). Restoring the previous pages excludes the
    /// fallback page.</summary>
    private async Task ApplyNoMatch()
    {
        var behavior = _config.EffectiveNoMatchBehavior;
        var previous = _inMatchedApp ? _previous : TakePagesBeforeEndedApp();

        _inMatchedApp = false;
        _previous = null;

        if (behavior == NoMatchProfileBehavior.FixedProfile)
        {
            if (_config.FallbackProfileId is { } fallback && fallback != _config.ActiveProfileId)
            {
                RememberCurrentState();
                using SwitchInFlight switching = BeginSwitch();
                Guid? rememberedWs = GetRememberedWorkspaceId(fallback);
                await _activation.ActivateProfile(fallback, manual: false, workspaceId: rememberedWs);

                bool hasFallbackTouchPage = _config.AppSwitchingFallbackTouchPageIndex is { } fti &&
                    fti >= 0 && fti < _pageManager.TouchButtonPages.Count;

                if (GetRememberedState() is { } saved)
                    await RestoreWorkspaceState(saved, skipTouch: hasFallbackTouchPage);
            }
        }
        else if (behavior == NoMatchProfileBehavior.RestorePrevious)
        {
            if (previous != null)
            {
                RememberCurrentState();
                await RestoreShownPages(previous);
            }

            // The fallback page below would replace the restored page, now or on the next window change.
            return;
        }

        if (_config.AppSwitchingFallbackTouchPageIndex is { } ti &&
            ti >= 0 && ti < _pageManager.TouchButtonPages.Count)
        {
            await _pageManager.ApplyTouchPage(ti);
        }
    }

    /// <summary>The profile, workspace, pages, open custom folder and wheel mode the deck shows.
    /// Pages and folders are kept by id, so adding or moving them in the meantime does not point
    /// at another entry.</summary>
    private sealed record ShownPages(
        Guid ProfileId,
        Guid WorkspaceId,
        Guid? TouchPage,
        Guid? RotaryPage,
        Guid? LeftPage,
        Guid? RightPage,
        Guid[] FolderPath,
        int FolderPageIndex,
        int? WheelModeIndex)
    {
        /// <summary>True when both show the same pages and folder. The wheel mode is left out:
        /// turning the wheel to another mode is not leaving the page.</summary>
        public bool SamePositionAs(ShownPages other) =>
            other != null &&
            ProfileId == other.ProfileId &&
            WorkspaceId == other.WorkspaceId &&
            TouchPage == other.TouchPage &&
            RotaryPage == other.RotaryPage &&
            LeftPage == other.LeftPage &&
            RightPage == other.RightPage &&
            FolderPageIndex == other.FolderPageIndex &&
            FolderPath.AsSpan().SequenceEqual(other.FolderPath);
    }

    private ShownPages CaptureShownPages()
    {
        Workspace workspace = _config.ActiveWorkspace;
        TouchButtonPage touchPage = workspace?.CurrentPageLayout ?? _pageManager.CurrentTouchButtonPage;
        Guid[] folderPath = workspace is { IsFolderOpen: true }
            ? [.. workspace.FolderPath.Select(static f => f.Id)]
            : [];
        int folderPageIndex = workspace?.OpenFolder?.CurrentPageIndex ?? 0;
        int? wheelModeIndex = workspace?.CurrentWheelHost?.WheelModeIndex;

        return new(
            _config.ActiveProfileId,
            _config.ActiveWorkspaceId,
            touchPage?.Id,
            _pageManager.CurrentRotaryButtonPage?.Id,
            _pageManager.GetCurrentRotaryPage(RotarySide.Left)?.Id,
            _pageManager.GetCurrentRotaryPage(RotarySide.Right)?.Id,
            folderPath,
            folderPageIndex,
            wheelModeIndex);
    }

    private void RememberCurrentState()
    {
        if (_config.ActiveProfileId == Guid.Empty || _config.ActiveWorkspaceId == Guid.Empty)
            return;

        lock (_memoryGate)
        {
            // Half-way through a switch the deck shows nothing worth remembering, see BeginSwitch.
            if (_switchesInFlight > 0)
                return;

            ShownPages shown = CaptureShownPages();
            _lastWorkspaceByProfile[shown.ProfileId] = shown.WorkspaceId;
            _lastStateByWorkspace[shown.WorkspaceId] = shown;
        }
    }

    /// <summary>
    /// Marks a switch of this service as running until the result is disposed. Evaluations are not
    /// serialized, and a manual switch can arrive at any time: while a switch still waits for the
    /// deck, the active ids already name its target, but the pages remembered for that target are
    /// not restored yet. Remembering then would replace them with the start page, so
    /// <see cref="RememberCurrentState"/> does nothing until the switch has finished.
    /// </summary>
    private SwitchInFlight BeginSwitch()
    {
        lock (_memoryGate)
            _switchesInFlight++;

        return new SwitchInFlight(this);
    }

    private sealed class SwitchInFlight(AppSwitchingService owner) : IDisposable
    {
        private bool _ended;

        public void Dispose()
        {
            lock (owner._memoryGate)
            {
                if (_ended) return;
                _ended = true;
                owner._switchesInFlight--;
            }
        }
    }

    private Guid? GetRememberedWorkspaceId(Guid profileId)
    {
        if (!_config.RememberProfileStateOnAutoSwitch)
            return null;

        Guid workspaceId;
        lock (_memoryGate)
        {
            if (!_lastWorkspaceByProfile.TryGetValue(profileId, out workspaceId))
                return null;
        }

        Profile profile = _config.Profiles?.FirstOrDefault(p => p.Id == profileId);
        return profile?.Workspaces?.Any(w => w.Id == workspaceId) == true ? workspaceId : null;
    }

    /// <summary>The state remembered for the active workspace, or null when there is none or
    /// <see cref="LoupedeckConfig.RememberProfileStateOnAutoSwitch"/> is off.</summary>
    private ShownPages GetRememberedState()
    {
        if (!_config.RememberProfileStateOnAutoSwitch)
            return null;

        lock (_memoryGate)
            return _lastStateByWorkspace.GetValueOrDefault(_config.ActiveWorkspaceId);
    }

    /// <summary>What to return to when a rule takes over now. A process-start rule may have switched the
    /// deck before its app got the focus; as long as the deck is still where that rule put it, this is
    /// what was shown before it.</summary>
    private ShownPages ShownBeforeRules()
    {
        ShownPages shown = CaptureShownPages();
        return _beforeStart != null && (_afterStart == null || IsWhereStartedRuleLeft(shown)) ? _beforeStart : shown;
    }

    /// <summary>True when the deck is still where the process-start rule put it. After a switch to another
    /// workspace, paging inside that workspace still counts; a rule that only changed the page has to
    /// show exactly that page.</summary>
    private bool IsWhereStartedRuleLeft(ShownPages shown)
    {
        bool switchedWorkspace = _beforeStart.ProfileId != _afterStart.ProfileId ||
                                 _beforeStart.WorkspaceId != _afterStart.WorkspaceId;
        return switchedWorkspace
            ? shown.ProfileId == _afterStart.ProfileId && shown.WorkspaceId == _afterStart.WorkspaceId
            : shown.SamePositionAs(_afterStart);
    }

    /// <summary>The pages to return to when the app of a process-start rule has ended without ever
    /// matching in the foreground, for example because its window title did not match the rule. Null when
    /// it still runs or the deck was switched elsewhere since.</summary>
    private ShownPages TakePagesBeforeEndedApp()
    {
        if (_beforeStart == null || _afterStart == null || IsProcessRunning(_startedProcess))
            return null;

        ShownPages before = IsWhereStartedRuleLeft(CaptureShownPages()) ? _beforeStart : null;
        ForgetStartedRule();
        return before;
    }

    private void ForgetStartedRule()
    {
        _beforeStart = null;
        _afterStart = null;
        _startedProcess = null;
    }

    /// <summary>Goes back to what was shown before a rule took over. A rule can change only the page
    /// within one profile, so the workspace and pages are restored as well as the profile. The open
    /// folder and the wheel mode are part of the remembered state: without
    /// <see cref="LoupedeckConfig.RememberProfileStateOnAutoSwitch"/> they stay as they are.
    /// Entries that no longer exist are left alone.</summary>
    private async Task RestoreShownPages(ShownPages shown)
    {
        using SwitchInFlight switching = BeginSwitch();

        if (shown.ProfileId != _config.ActiveProfileId)
            await _activation.ActivateProfile(shown.ProfileId, manual: false, workspaceId: shown.WorkspaceId);
        else if (shown.WorkspaceId != _config.ActiveWorkspaceId)
            await _activation.ActivateWorkspace(shown.WorkspaceId, manual: false);

        if (_config.RememberProfileStateOnAutoSwitch)
        {
            await RestoreWorkspaceState(shown, skipTouch: false);
            return;
        }

        if (PageLookup.ResolveIndex(_pageManager.TouchButtonPages, shown.TouchPage, null) is { } touch)
            await _pageManager.ApplyTouchPage(touch);

        RestoreRotaryPage(RotarySide.Both, shown.RotaryPage);
        RestoreRotaryPage(RotarySide.Left, shown.LeftPage);
        RestoreRotaryPage(RotarySide.Right, shown.RightPage);
    }

    private async Task RestoreWorkspaceState(ShownPages shown, bool skipTouch)
    {
        if (_config.ActiveWorkspaceId != shown.WorkspaceId)
            return;

        if (!skipTouch)
            await RestoreTouchAndFolderAsync(shown);

        RestoreRotaryPage(RotarySide.Both, shown.RotaryPage);
        RestoreRotaryPage(RotarySide.Left, shown.LeftPage);
        RestoreRotaryPage(RotarySide.Right, shown.RightPage);

        if (!skipTouch || _config.ActiveWorkspace?.IndependentWheelPages == true)
            RestoreWheelMode(shown.WheelModeIndex);
    }

    private async Task RestoreTouchAndFolderAsync(ShownPages shown)
    {
        bool willOpenFolder = HasResolvableFolder(shown.FolderPath);
        if (PageLookup.ResolveIndex(_pageManager.TouchButtonPages, shown.TouchPage, null) is { } touch)
            await _pageManager.ApplyTouchPage(touch, draw: !willOpenFolder);

        await RestoreFolderAsync(shown.FolderPath, shown.FolderPageIndex);
    }

    private bool HasResolvableFolder(Guid[] folderPath) =>
        folderPath is { Length: > 0 } &&
        _config.ActiveWorkspace?.EnumerateFolders().Any(f => f.Id == folderPath[0]) == true;

    private async Task RestoreFolderAsync(Guid[] folderPath, int folderPageIndex)
    {
        if (folderPath is not { Length: > 0 })
        {
            if (_config.ActiveWorkspace is { IsFolderOpen: true })
                await _pageManager.CloseFolders();
            return;
        }

        await _pageManager.SetFolderPath(folderPath);

        if (folderPageIndex > 0 &&
            _config.ActiveWorkspace?.OpenFolder is { } open &&
            open.Id == folderPath[^1] &&
            folderPageIndex < open.PageCount)
        {
            await _pageManager.GotoFolderPage(folderPageIndex);
        }
    }

    private void RestoreWheelMode(int? wheelModeIndex)
    {
        if (wheelModeIndex is not { } index || index < 0) return;

        IWheelModeHost host = _config.ActiveWorkspace?.CurrentWheelHost;
        if (host == null || index >= host.WheelModes.Count || host.WheelModeIndex == index)
            return;

        host.WheelModeIndex = index;
        _deviceController.ReloadWheel();
    }

    private void RestoreRotaryPage(RotarySide side, Guid? pageId)
    {
        if (PageLookup.ResolveIndex(_pageManager.GetRotaryPages(side), pageId, null) is { } index)
            _pageManager.ApplyRotaryPage(side, index);
    }

    /// <summary>Applies a rule's actions: activate profile (opening its remembered workspace when
    /// enabled, else its home), then workspace, then optional touch/rotary page inside the resulting
    /// workspace (falling back to remembered state when enabled), then the pages of its companions.</summary>
    private async Task ApplyRule(ContextRule rule)
    {
        bool profileChanging = rule.ActivateProfileId is { } pid && pid != _config.ActiveProfileId;

        // Pages of a rule without a workspace are pages of its profile's home workspace, so such a
        // rule opens home and not the workspace the profile was left in.
        Guid? targetWorkspaceId = rule.ActivateWorkspaceId ??
            (profileChanging && !HasPageTargets(rule)
                ? GetRememberedWorkspaceId(rule.ActivateProfileId.Value)
                : null);

        bool workspaceChanging = profileChanging ||
            (targetWorkspaceId is { } wid && wid != _config.ActiveWorkspaceId);

        if (workspaceChanging)
            RememberCurrentState();

        using SwitchInFlight switching = workspaceChanging ? BeginSwitch() : null;

        if (profileChanging)
            await _activation.ActivateProfile(rule.ActivateProfileId.Value, manual: false, workspaceId: targetWorkspaceId);
        else if (targetWorkspaceId is { } targetWs && targetWs != _config.ActiveWorkspaceId)
            await _activation.ActivateWorkspace(targetWs, manual: false);

        ShownPages remembered = workspaceChanging ? GetRememberedState() : null;

        // ApplyTouchPage/ApplyRotaryPage are no-ops when the index already matches, so re-focusing
        // the same app does not flicker the deck.
        // A page id wins when it resolves in the resulting workspace; otherwise the legacy index applies.
        int? ruleTouch = PageLookup.ResolveIndex(_pageManager.TouchButtonPages, rule.TouchPageId, rule.TouchPageIndex);
        int? ruleRotary = PageLookup.ResolveIndex(_pageManager.RotaryButtonPages, rule.RotaryPageId, rule.RotaryPageIndex);
        int? ruleLeft = PageLookup.ResolveIndex(_pageManager.GetRotaryPages(RotarySide.Left), rule.LeftRotaryPageId, null);
        int? ruleRight = PageLookup.ResolveIndex(_pageManager.GetRotaryPages(RotarySide.Right), rule.RightRotaryPageId, null);

        if (ruleTouch is { } ti)
        {
            await _pageManager.ApplyTouchPage(ti);
        }
        else if (remembered != null)
        {
            await RestoreTouchAndFolderAsync(remembered);
        }

        if (ruleRotary is { } ri)
            _pageManager.ApplyRotaryPage(ri);
        else if (remembered != null)
            RestoreRotaryPage(RotarySide.Both, remembered.RotaryPage);

        if (ruleLeft is { } li)
            _pageManager.ApplyRotaryPage(RotarySide.Left, li);
        else if (remembered != null)
            RestoreRotaryPage(RotarySide.Left, remembered.LeftPage);

        if (ruleRight is { } rri)
            _pageManager.ApplyRotaryPage(RotarySide.Right, rri);
        else if (remembered != null)
            RestoreRotaryPage(RotarySide.Right, remembered.RightPage);

        if (remembered != null &&
            (ruleTouch == null || _config.ActiveWorkspace?.IndependentWheelPages == true))
        {
            RestoreWheelMode(remembered.WheelModeIndex);
        }

        ApplyCompanionTargets(rule);
    }

    /// <summary>True when the rule names a page to open, on this device or on a companion.</summary>
    private static bool HasPageTargets(ContextRule rule) =>
        rule.TouchPageId != null ||
        rule.TouchPageIndex != null ||
        rule.RotaryPageId != null ||
        rule.RotaryPageIndex != null ||
        rule.LeftRotaryPageId != null ||
        rule.RightRotaryPageId != null ||
        rule.CompanionPageTargets is { Count: > 0 };

    /// <summary>
    /// On a master, opens the rule's companion pages. A companion follows the workspace switch above
    /// asynchronously, so each target waits until it arrived in the workspace this device now shows.
    /// </summary>
    private void ApplyCompanionTargets(ContextRule rule)
    {
        if (rule.CompanionPageTargets is not { Count: > 0 } targets || !_companions.IsMaster(_deviceKey))
            return;

        foreach (CompanionPageTarget target in targets)
            _ = _companionNavigation.SetArrivalTarget(_deviceKey, _config.ActiveWorkspaceId, target);
    }

    // ── Process-start detection ──────────────────────────────────────────────

    private void OnProcessPollTick(object sender, EventArgs e)
    {
        try
        {
            if (!_config.AppSwitchingEnabled || _manualOverride) return;
            if (_companions.IsCompanion(_deviceKey)) return;
            if (_exclusiveMode.IsActive || _folderNav.IsActive || _deviceController.IsDeviceOff) return;

            var nowRunning = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ContextRule started = null;

            foreach (var rule in _config.ContextRules)
            {
                if (!rule.ActivateOnProcessStart) continue;
                var name = ContextRuleMatcher.Normalize(rule.ProcessName);
                if (string.IsNullOrEmpty(name)) continue;
                if (!IsProcessRunning(name)) continue;

                nowRunning.Add(name);

                // Newly appeared since the last poll → treat as "just started".
                if (!_runningProcesses.Contains(name) && (started == null || rule.Priority > started.Priority))
                    started = rule;
            }

            _runningProcesses = nowRunning;

            if (started != null)
                _ = ApplyStartedRule(started);
            else
                _ = RestoreAfterEndedApp();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AppSwitch] process poll failed: {ex.Message}");
        }
    }

    /// <summary>Applies a rule whose process just started. Its app may get the focus much later, so what
    /// the deck showed is remembered here, before the switch.</summary>
    internal async Task ApplyStartedRule(ContextRule rule)
    {
        try
        {
            // Inside a matched app the pages to return to are already known.
            if (_inMatchedApp)
            {
                await ApplyRule(rule);
                return;
            }

            ShownPages before = ShownBeforeRules();
            _beforeStart = before;
            _afterStart = null;
            _startedProcess = ContextRuleMatcher.Normalize(rule.ProcessName);
            try
            {
                await ApplyRule(rule);
            }
            finally
            {
                // Cleared when the app got the focus while the rule was still being applied.
                if (ReferenceEquals(_beforeStart, before))
                    _afterStart = CaptureShownPages();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AppSwitch] process start rule failed: {ex.Message}");
        }
    }

    /// <summary>Undoes a process-start rule once its app has ended. Usually the window change on closing
    /// the app already does this; the poll covers an app that ends in the background or lingers after its
    /// window closed.</summary>
    private async Task RestoreAfterEndedApp()
    {
        try
        {
            if (_config.EffectiveNoMatchBehavior == NoMatchProfileBehavior.RestorePrevious &&
                TakePagesBeforeEndedApp() is { } previous)
            {
                RememberCurrentState();
                await RestoreShownPages(previous);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AppSwitch] restore after process end failed: {ex.Message}");
        }
    }

    private HashSet<string> SnapshotRelevantProcesses()
    {
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in _config.ContextRules)
        {
            if (!rule.ActivateOnProcessStart) continue;
            var name = ContextRuleMatcher.Normalize(rule.ProcessName);
            if (!string.IsNullOrEmpty(name) && IsProcessRunning(name))
                running.Add(name);
        }

        return running;
    }

    /// <summary>True when a process with the bare name is running. Mirrors the macro
    /// "process running" test (<c>Process.GetProcessesByName</c> matches the bare name on both OSes).</summary>
    private static bool IsProcessRunning(string normalizedName)
    {
        try
        {
            return Process.GetProcessesByName(normalizedName).Length > 0;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AppSwitch] process lookup '{normalizedName}' failed: {ex.Message}");
            return false;
        }
    }
}
