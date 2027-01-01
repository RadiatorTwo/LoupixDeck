using System.ComponentModel;
using System.Text.Json.Serialization;
using LoupixDeck.Commands.Base;
using LoupixDeck.Localization;
using LoupixDeck.Models;
using LoupixDeck.Models.Companion;
using LoupixDeck.Models.Macros;
using LoupixDeck.PluginSdk;
using LoupixDeck.Services.Commands;
using LoupixDeck.Services.Companion;
using LoupixDeck.Services.Macros;
using LoupixDeck.Services.Portable;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LoupixDeck.Services.Mcp;

/// <summary>Profile rules, companion decks, macros and pressing a control.</summary>
public sealed partial class DeckTools
{
    /// <summary>How long a pressed command may run before the tool answers without its result.</summary>
    private static readonly TimeSpan PressTimeout = TimeSpan.FromSeconds(20);

    // ───────── Profile rules ─────────

    [McpServerTool(Name = "get_profile_rules", ReadOnly = true, OpenWorld = false)]
    [Description("Returns the rules that switch profile, workspace or page when a program comes to the front.")]
    public Task<RulesSummary> GetProfileRules(
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(() => DescribeRules(FindDevice(device)));

    [McpServerTool(Name = "set_profile_rule", Destructive = true, OpenWorld = false)]
    [Description("Adds a profile rule, or replaces one, and saves it. A rule needs a program or a window title, and something to " +
                 "switch to. Turn the rules on with set_rule_options. Undo does not cover rules.")]
    public Task<RulesSummary> SetProfileRule(
        [Description("Number of the rule to replace, from get_profile_rules. Omit to add one.")] int? rule = null,
        [Description("Program as the system names its process, for example chrome or Photoshop. .exe is ignored.")] string process = null,
        [Description("Text the window title has to contain.")] string titleContains = null,
        [Description("Profile to switch to.")] string profile = null,
        [Description("Workspace to switch to, in that profile or else in the active one.")] string workspace = null,
        [Description("Touch page to show there.")] int? page = null,
        [Description("Dial page to show there, on a deck without side strips.")] int? dialPage = null,
        [Description("Left dial page to show there, on a deck with side strips.")] int? leftDialPage = null,
        [Description("Right dial page to show there, on a deck with side strips.")] int? rightDialPage = null,
        [Description("The matching rule with the highest priority wins.")] int priority = 0,
        [Description("Also switch when the program starts, before it comes to the front.")] bool onProgramStart = false,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        DeviceHost host = FindDevice(device);
        EnsureNoDialog();
        EnsureNotCompanion(host);
        LoupedeckConfig config = host.Controller.Config;
        if (string.IsNullOrWhiteSpace(process) && string.IsNullOrWhiteSpace(titleContains))
            throw new McpException("Give process or titleContains.");
        if (onProgramStart && string.IsNullOrWhiteSpace(process))
            throw new McpException("onProgramStart needs process.");
        if (profile == null && workspace == null && page == null && dialPage == null && leftDialPage == null && rightDialPage == null)
            throw new McpException("Give what to switch to.");
        if (rule is { } number && (number < 1 || number > config.ContextRules.Count))
            throw new McpException($"There is no rule {number}. There are {config.ContextRules.Count}.");
        if (HasStrips(host) ? dialPage != null : leftDialPage != null || rightDialPage != null)
            throw new McpException(HasStrips(host) ? "Use leftDialPage and rightDialPage on this deck." : "This deck has no side strips. Use dialPage.");

        Profile targetProfile = FindProfile(host, profile);
        Workspace targetWorkspace = workspace != null ? FindWorkspace(targetProfile, workspace)
            : profile == null ? config.ActiveWorkspace : targetProfile.HomeWorkspace;
        // A page belongs to one workspace, so a rule for a page names that too.
        bool toPage = page != null || dialPage != null || leftDialPage != null || rightDialPage != null;
        ContextRule edited = new()
        {
            ProcessName = process?.Trim() ?? string.Empty,
            TitleContains = titleContains ?? string.Empty,
            ActivateProfileId = profile != null || workspace != null || toPage ? targetProfile.Id : null,
            ActivateWorkspaceId = workspace != null || toPage ? targetWorkspace.Id : null,
            TouchPageId = PageId(targetWorkspace.TouchButtonPages, page),
            RotaryPageId = PageId(targetWorkspace.RotaryButtonPages, dialPage),
            LeftRotaryPageId = PageId(targetWorkspace.LeftRotaryButtonPages, leftDialPage),
            RightRotaryPageId = PageId(targetWorkspace.RightRotaryButtonPages, rightDialPage),
            Priority = priority,
            ActivateOnProcessStart = onProgramStart
        };
        if (rule is { } replaced)
        {
            edited.CompanionPageTargets = config.ContextRules[replaced - 1].CompanionPageTargets;
            config.ContextRules[replaced - 1] = edited;
        }
        else
        {
            config.ContextRules.Add(edited);
        }

        await Save(host);
        return DescribeRules(host);
    });

    [McpServerTool(Name = "delete_profile_rule", Destructive = true, OpenWorld = false)]
    [Description("Deletes a profile rule and returns it. Undo does not cover rules.")]
    public Task<RuleSummary> DeleteProfileRule(
        [Description("Number of the rule from get_profile_rules. The ones after it move up.")] int rule,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        DeviceHost host = FindDevice(device);
        EnsureNoDialog();
        EnsureNotCompanion(host);
        RuleSummary deleted = DescribeRules(host).Rules.ElementAtOrDefault(rule - 1) ?? throw new McpException($"There is no rule {rule}.");
        host.Controller.Config.ContextRules.RemoveAt(rule - 1);
        await Save(host);
        return deleted;
    });

    [McpServerTool(Name = "set_rule_options", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Turns the profile rules on or off and chooses what happens when none matches, and how a profile comes back.")]
    public Task<RulesSummary> SetRuleOptions(
        [Description("Whether the rules are used.")] bool? enabled = null,
        [Description("KeepCurrent, RestorePrevious or FixedProfile.")] string whenNoneMatches = null,
        [Description("Profile for FixedProfile.")] string profile = null,
        [Description("Whether a profile the rules come back to shows the workspace, pages, folder and wheel mode it was left with, unless the rule names others. They are kept until LoupixDeck is closed. False opens the home workspace and its start page.")] bool? rememberState = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        DeviceHost host = FindDevice(device);
        EnsureNoDialog();
        EnsureNotCompanion(host);
        LoupedeckConfig config = host.Controller.Config;
        NoMatchProfileBehavior? behavior = whenNoneMatches == null ? null : Parse<NoMatchProfileBehavior>(whenNoneMatches, "whenNoneMatches");
        Guid? fallback = profile == null ? config.FallbackProfileId : FindProfile(host, profile).Id;
        if (behavior == NoMatchProfileBehavior.FixedProfile && fallback == null)
            throw new McpException("FixedProfile needs a profile.");
        config.FallbackProfileId = fallback;
        config.NoMatchBehavior = behavior ?? config.NoMatchBehavior;
        config.AppSwitchingEnabled = enabled ?? config.AppSwitchingEnabled;
        config.RememberProfileStateOnAutoSwitch = rememberState ?? config.RememberProfileStateOnAutoSwitch;
        await Save(host);
        return DescribeRules(host);
    });

    private static Guid? PageId<T>(IReadOnlyList<T> pages, int? number) where T : ButtonPageBase => number is not { } wanted ? null
        : wanted >= 1 && wanted <= (pages?.Count ?? 0) ? pages[wanted - 1].Id
        : throw new McpException($"There is no page {wanted}. That workspace has {pages?.Count ?? 0}.");

    private static RulesSummary DescribeRules(DeviceHost host)
    {
        LoupedeckConfig config = host.Controller.Config;
        return new RulesSummary(config.AppSwitchingEnabled, config.NoMatchBehavior?.ToString(),
            config.Profiles.FirstOrDefault(p => p.Id == config.FallbackProfileId)?.Name, config.RememberProfileStateOnAutoSwitch,
            [
                .. config.ContextRules.Select((r, i) =>
                {
                    Profile profile = config.Profiles.FirstOrDefault(p => p.Id == r.ActivateProfileId);
                    Workspace workspace = config.Profiles.SelectMany(static p => p.Workspaces).FirstOrDefault(w => w.Id == r.ActivateWorkspaceId);
                    return new RuleSummary(i + 1, r.ProcessName, r.TitleContains, profile?.Name, workspace?.Name,
                        Number(workspace?.TouchButtonPages, r.TouchPageId), Number(workspace?.RotaryButtonPages, r.RotaryPageId),
                        Number(workspace?.LeftRotaryButtonPages, r.LeftRotaryPageId), Number(workspace?.RightRotaryButtonPages, r.RightRotaryPageId),
                        r.Priority, r.ActivateOnProcessStart);
                })
            ]);

        static int? Number<T>(IReadOnlyList<T> pages, Guid? id) where T : ButtonPageBase =>
            id == null || pages?.FirstOrDefault(p => p.Id == id) is not { } page ? null : pages.ToList().IndexOf(page) + 1;
    }

    // ───────── Companion decks ─────────

    [McpServerTool(Name = "get_companions", ReadOnly = true, OpenWorld = false)]
    [Description("Returns the companion groups, in which decks follow the profiles and workspaces of a master deck, and all known decks.")]
    public Task<CompanionsSummary> GetCompanions() => OnUi(() => DescribeCompanions(Companions(FindDevice(null))));

    [McpServerTool(Name = "edit_companions", Destructive = true, OpenWorld = false)]
    [Description("Changes the companion groups. A companion takes over the profiles of its master, so changing who belongs to a " +
                 "group needs the user's approval. Undo does not cover groups.")]
    public Task<CompanionsSummary> EditCompanions(
        [Description("What to do. Pause lasts until the app restarts, Stop until Start.")] CompanionOperation operation,
        [Description("Group name or id; for CreateGroup the name of the new one.")] string group,
        [Description("Deck key from get_companions, for SetMaster, AddCompanion and RemoveCompanion.")] string deck = null,
        [Description("New name, for RenameGroup.")] string name = null,
        [Description("For Follow: which pages companions switch with the master. Off, TouchPages or TouchAndRotaryPages.")] string pages = null,
        [Description("For Follow: whether companions open the same folders.")] bool? folders = null,
        [Description("For Follow: whether companions show the wallpaper of the master.")] bool? backgrounds = null) => OnUi(async () =>
    {
        ICompanionCoordinator companions = Companions(FindDevice(null));
        EnsureNoDialog();
        if (operation == CompanionOperation.CreateGroup)
        {
            string created = RequireName(group);
            EnsureUnused(companions.Groups.Select(static g => g.Name), created);
            companions.CreateGroup(created);
            return DescribeCompanions(companions);
        }

        CompanionGroup target = FindNamed(companions.Groups, group, static g => g.Name, static g => g.Id, "companion group");
        string error = null;
        if (operation is CompanionOperation.SetMaster or CompanionOperation.AddCompanion or CompanionOperation.RemoveCompanion
            or CompanionOperation.DeleteGroup)
        {
            string deckName = operation == CompanionOperation.DeleteGroup ? null
                : companions.GetKnownDevices().FirstOrDefault(d => d.Key == deck)?.DisplayName
                  ?? throw new McpException($"There is no deck '{deck}'. Use get_companions.");
            await Ask(Loc.Tr("Mcp_CompanionTitle"), "Mcp_CompanionMessage", [operation switch
            {
                CompanionOperation.SetMaster => Loc.Tr("Mcp_CompanionSetMaster", deckName),
                CompanionOperation.AddCompanion => Loc.Tr("Mcp_CompanionAdd", deckName),
                CompanionOperation.RemoveCompanion => Loc.Tr("Mcp_CompanionRemove", deckName),
                _ => Loc.Tr("Mcp_CompanionDelete")
            }], target.Name);
            EnsureNoDialog();
        }

        switch (operation)
        {
            case CompanionOperation.RenameGroup:
                string renamed = RequireName(name);
                EnsureUnused(companions.Groups.Where(g => g.Id != target.Id).Select(static g => g.Name), renamed);
                companions.RenameGroup(target.Id, renamed);
                break;
            case CompanionOperation.DeleteGroup:
                companions.RemoveGroup(target.Id);
                break;
            case CompanionOperation.SetMaster:
                companions.TrySetMaster(target.Id, deck, out error);
                break;
            case CompanionOperation.AddCompanion:
                companions.TryAddCompanion(target.Id, deck, out error);
                break;
            case CompanionOperation.RemoveCompanion:
                companions.RemoveCompanion(target.Id, deck);
                break;
            case CompanionOperation.Follow:
                if (pages == null && folders == null && backgrounds == null)
                    throw new McpException("Give pages, folders or backgrounds.");
                CompanionPageFollowMode? mode = pages == null ? null : Parse<CompanionPageFollowMode>(pages, "pages");
                if (mode is { } follow)
                    companions.SetPageFollow(target.Id, follow);
                if (folders is { } followFolders)
                    companions.SetFolderFollow(target.Id, followFolders);
                if (backgrounds is { } followBackgrounds)
                    companions.SetBackgroundFollow(target.Id, followBackgrounds);
                break;
            case CompanionOperation.Pause:
            case CompanionOperation.Resume:
                companions.SetPaused(target.MasterDeviceKey, operation == CompanionOperation.Pause);
                break;
            case CompanionOperation.Stop:
            case CompanionOperation.Start:
                companions.SetStopped(target.Id, operation == CompanionOperation.Stop);
                break;
        }

        return error == null ? DescribeCompanions(companions) : throw new McpException(error);
    });

    private static CompanionsSummary DescribeCompanions(ICompanionCoordinator companions) => new(
        [
            .. companions.Groups.Select(g => new CompanionGroupSummary(g.Id.ToString(), g.Name, g.MasterDeviceKey, [.. g.CompanionDeviceKeys],
                g.PageFollow.ToString(), g.FolderFollow, g.BackgroundFollow, companions.IsPaused(g.MasterDeviceKey), g.Stopped))
        ],
        [.. companions.GetKnownDevices().Select(d => new CompanionDeckSummary(d.Key, d.DisplayName, d.IsOnline, d.Role.ToString(), companions.CanJoinGroup(d.Key)))]);

    // ───────── Macros ─────────

    [McpServerTool(Name = "list_macros", ReadOnly = true, OpenWorld = false)]
    [Description("Lists the macros with their steps as the JSON that set_macro takes.")]
    public Task<IReadOnlyList<MacroSummary>> ListMacros() => OnUi<IReadOnlyList<MacroSummary>>(() =>
        [.. Macros().Macros.Select(m => new MacroSummary(m.Name, m.ExecutionMode.ToString(), MacroSteps.Format(Macros(), m)))]);

    [McpServerTool(Name = "set_macro", Destructive = true, OpenWorld = false)]
    [Description("Creates a macro, or replaces all steps of the one with that name, after the user has approved the steps. To run it " +
                 "from a control, assign its action from list_actions. Undo does not cover macros.")]
    public Task<string> SetMacro(
        [Description("Name of the macro, without ( ) , and &.")] string name,
        [Description("""
            The steps as a JSON array, for example [{"StepType":"KeyCombination","Keys":"Ctrl+C"},{"StepType":"Delay","Milliseconds":200}].
            StepType and its properties:
            Text: Text. PasteText: Text, PasteKeys (optional). KeyCombination: Keys. KeyDown, KeyUp: Key. Delay: Milliseconds.
            Mouse: Action (Click, Down, Up, MoveRelative, MoveAbsolute, Scroll), Button (Left, Right, Middle), X, Y, Amount.
            Command: CommandString, such as System.NextPage or Name(value).
            RepeatStart: Count, or Infinite, or CountMode "Variable" with CountVariable; LoopDelayMilliseconds. RepeatEnd.
            SetVariable: Name, Operation (Set, Increment, Decrement), Value.
            If: Condition. Else. EndIf. WaitForCondition: Condition, TimeoutMilliseconds, PollIntervalMilliseconds, OnTimeout (Fail, Continue).
            Prompt: Message, VariableName, DefaultValue, InputType (Text, Integer, Decimal, Boolean, Selection), SelectionItems.
            Condition is an object: Type (ProcessRunning, ActiveWindowProcessIs, ActiveWindowTitleContains, Variable,
            TriggerButtonReleased, TriggerButtonPressedAgain, OperatingSystem), Target (program, title or variable), Operator (Equals,
            NotEquals, Contains, GreaterThan, GreaterOrEqual, LessThan, LessOrEqual), Operand, Platform (Windows, Linux, MacOS), Negate.
            """)] string steps,
        [Description("When it is started while it runs: RunOnce ignores that, RestartOnTrigger, AllowParallel.")] string mode = null) => OnUi(async () =>
    {
        IMacroManager macros = Macros();
        EnsureNoDialog();
        string title = RequireName(name);
        if (!MacroManager.HasValidNameCharacters(title))
            throw new McpException("The name must not contain ( ) , or &.");
        Macro existing = macros.Get(title);
        Macro macro = MacroSteps.Parse(macros, existing?.Name ?? title, steps);
        macro.ExecutionMode = mode != null ? Parse<MacroExecutionMode>(mode, "mode") : existing?.ExecutionMode ?? MacroExecutionMode.RunOnce;

        bool asked = await Ask(Loc.Tr("Mcp_MacroTitle"), existing == null ? "Mcp_MacroCreateMessage" : "Mcp_MacroReplaceMessage",
            MacroSteps.Describe(macro), macro.Name);
        EnsureNoDialog();
        List<Macro> all = [.. macros.Macros];
        int index = all.FindIndex(m => m.Name.Trim().Equals(macro.Name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
            all[index] = macro;
        else
            all.Add(macro);
        macros.ReplaceAll(all);
        unseen.SetMacro(macro.Name, seen: asked);
        return index >= 0 ? "Replaced." : "Created.";
    });

    [McpServerTool(Name = "delete_macro", Destructive = true, OpenWorld = false)]
    [Description("Deletes a macro after the user has approved it. Controls that use it stay, but do nothing. Undo does not cover macros.")]
    public Task<string> DeleteMacro([Description("Name from list_macros.")] string name) => OnUi(async () =>
    {
        IMacroManager macros = Macros();
        EnsureNoDialog();
        Macro target = macros.Get(name) ?? throw new McpException($"There is no macro '{name}'. Use list_macros.");
        await Ask(Loc.Tr("Mcp_DeleteTitle"), "Mcp_DeleteMacroMessage", [target.Name]);
        EnsureNoDialog();
        macros.ReplaceAll(macros.Macros.Where(m => m != target));
        unseen.SetMacro(target.Name, seen: true);
        return "Deleted.";
    });

    private IMacroManager Macros() => FindDevice(null).Provider.GetRequiredService<IMacroManager>();

    // ───────── Pressing ─────────

    [McpServerTool(Name = "press_control", Destructive = true, OpenWorld = true)]
    [Description("Runs the command of a key, dial or LED button once, to try it out. It really happens, so the user has to approve " +
                 "it, each time or for a while. A command or macro set up without a question is asked on its first press in any " +
                 "case. The state of the button does not change.")]
    public Task<string> PressControl(
        [Description("Number of the key, dial or LED button.")] int number,
        [Description("Key, Dial or Led.")] ControlKind control = ControlKind.Key,
        [Description("For a dial: Press, TurnLeft, TurnRight or StripTap.")] DialGesture gesture = DialGesture.Press,
        [Description("Page number. Omit for the page shown.")] int? page = null,
        [Description("Folder of a key, by name or id.")] string folder = null,
        [Description("Device id from list_devices. Omit for the main deck.")] string device = null) => OnUi(async () =>
    {
        Deck deck = FindDeck(device, null);
        DeviceHost host = deck.Host;
        CommandSlot slot = FindCommands(deck, control, number, gesture, page, folder);
        UnseenParts hidden = FindUnseen(host, slot.Commands);
        await Ask(Loc.Tr("Mcp_PressTitle"), hidden.Any ? "Mcp_PressUnseenMessage" : "Mcp_PressMessage",
            [slot.Commands.ToLegacyString(), .. hidden.Lines], NameOf(host), slot.Place);
        EnsureRunning(host);

        // The answer covers what the question showed, and it may have taken a while.
        UnseenParts now = FindUnseen(host, slot.Commands);
        if (!now.Commands.SequenceEqual(hidden.Commands) || !now.Lines.SequenceEqual(hidden.Lines))
            throw new McpException("A command or macro of this control was changed meanwhile. Nothing was run.");
        unseen.SetCommands(hidden.Commands, seen: true);
        foreach (Macro macro in hidden.Macros)
            unseen.SetMacro(macro.Name, seen: true);

        // Off the UI thread, like a real press: a command may wait for the deck or for this thread.
        ICommandService commands = host.Provider.GetRequiredService<ICommandService>();
        Task run = Task.Run(() => commands.ExecuteCommand(slot.Commands, slot.Target, slot.Source, slot.Ticks, slot.ButtonKey));
        if (await Task.WhenAny(run, Task.Delay(PressTimeout)) != run)
            return "The command is still running.";
        await run;
        return "Done. LoupixDeck does not report whether the command had an effect.";
    });

    /// <summary>What a press would run that the user was never shown.</summary>
    /// <param name="Commands">Guarded commands of the control that were assigned during a pause.</param>
    /// <param name="Macros">Macros the control runs that were saved during a pause.</param>
    private sealed record UnseenParts(IReadOnlyList<string> Commands, IReadOnlyList<Macro> Macros)
    {
        public bool Any => Commands.Count > 0 || Macros.Count > 0;

        /// <summary>The macros with their steps, as the question for saving one shows them.</summary>
        public IEnumerable<string> Lines => Macros.SelectMany(static m => MacroSteps.Describe(m).Prepend($"{m.Name}:"));
    }

    /// <summary>Finds what the pause for presses does not cover. A macro is followed into the macros its command steps
    /// run, as far as their names are written out: a name that comes from a variable is not known before the run.</summary>
    private UnseenParts FindUnseen(DeviceHost host, CommandBinding commands)
    {
        ICommandRegistry registry = host.Provider.GetRequiredService<ICommandRegistry>();
        IMacroManager macros = host.Provider.GetRequiredService<IMacroManager>();
        List<Macro> run = [];
        Stack<CommandCall> open = new(commands.Reverse());
        while (open.TryPop(out CommandCall call))
        {
            if (call.Name != PortableCommandScanner.MacroCommandName
                || call.GetParameters(registry.Get(call.Name)?.Info) is not [string name]
                || macros.Get(name) is not { } macro || run.Contains(macro))
                continue;

            run.Add(macro);
            foreach (CommandCall inner in macro.Steps.OfType<CommandStep>().SelectMany(static s => s.CommandString ?? CommandBinding.Empty).Reverse())
                open.Push(inner);
        }

        return new UnseenParts(
            [.. commands.Where(c => GuardedCommands.Contains(registry, c.Name)).Select(static c => c.ToLegacyString()).Where(unseen.HasCommand).Distinct()],
            [.. run.Where(m => unseen.HasMacro(m.Name))]);
    }
}

/// <summary>Macro steps as an agent writes them.</summary>
public static class MacroSteps
{
    /// <summary>Reads the steps the way the macro file is read, but refuses what that would skip silently.</summary>
    public static Macro Parse(IMacroManager macros, string name, string steps)
    {
        JArray given;
        try
        {
            given = JArray.Parse(steps ?? string.Empty);
        }
        catch (JsonException ex)
        {
            throw new McpException($"steps is not a JSON array: {ex.Message}");
        }

        if (given.Count == 0 || given.Any(static s => s is not JObject))
            throw new McpException("Give at least one step, each as a JSON object.");
        for (int i = 0; i < given.Count; i++)
            if (!Enum.TryParse(given[i]["StepType"]?.ToString(), true, out MacroStepType type) || !Enum.IsDefined(type))
                throw new McpException($"Step {i + 1} has no known StepType.");

        JObject document = new() { ["Macros"] = new JArray(new JObject { ["Name"] = name, ["Steps"] = given.DeepClone() }) };
        Macro macro = macros.DeserializeSubset(document.ToString()).FirstOrDefault();
        if (macro == null || macro.Steps.Count != given.Count)
            throw new McpException("A step has a value of the wrong kind, such as text for a number or an unknown name for an option.");

        JArray read = StepsOf(macros, macro);
        for (int i = 0; i < given.Count; i++)
            if (FindUnknown((JObject)given[i], (JObject)read[i]) is { } unknown)
                throw new McpException($"Step {i + 1} ({macro.Steps[i].StepType}) has no property '{unknown}'.");
        if (FindUnbalanced(macro.Steps) is { } problem)
            throw new McpException(problem);
        return macro;
    }

    /// <summary>The steps as <see cref="Parse"/> reads them.</summary>
    public static string Format(IMacroManager macros, Macro macro) => StepsOf(macros, macro).ToString(Formatting.None);

    private static JArray StepsOf(IMacroManager macros, Macro macro) =>
        (JArray)JObject.Parse(macros.SerializeSubset([macro]))["Macros"][0]["Steps"];

    /// <summary>Every step on its own line, with everything it types or runs: the user decides by this text.</summary>
    public static IEnumerable<string> Describe(Macro macro) => macro.Steps.Select((s, i) =>
    {
        string extra = s switch
        {
            PasteTextStep { PasteKeys.Length: > 0 } paste => $" ({paste.PasteKeys})",
            PromptStep prompt when string.Join(", ", prompt.SelectionItems.Prepend(prompt.DefaultValue)
                .Where(static t => !string.IsNullOrEmpty(t))) is { Length: > 0 } values => $" ({values})",
            _ => string.Empty
        };
        return $"{i + 1}. {s.TypeText}: {s.ValueText}{extra}";
    });

    private static string FindUnknown(JObject given, JObject read)
    {
        foreach (JProperty property in given.Properties())
        {
            if (!read.TryGetValue(property.Name, StringComparison.OrdinalIgnoreCase, out JToken known))
                return property.Name;
            if (property.Value is JObject inner && known is JObject innerKnown && FindUnknown(inner, innerKnown) is { } unknown)
                return $"{property.Name}.{unknown}";
        }

        return null;
    }

    private static string FindUnbalanced(IEnumerable<MacroStep> steps)
    {
        Stack<MacroStepType> open = [];
        foreach (MacroStep step in steps)
        {
            switch (step.StepType)
            {
                case MacroStepType.If or MacroStepType.RepeatStart:
                    open.Push(step.StepType);
                    break;
                case MacroStepType.Else when !open.TryPeek(out MacroStepType block) || block != MacroStepType.If:
                    return "Else has no If before it.";
                case MacroStepType.EndIf when !open.TryPop(out MacroStepType block) || block != MacroStepType.If:
                    return "EndIf has no matching If.";
                case MacroStepType.RepeatEnd when !open.TryPop(out MacroStepType block) || block != MacroStepType.RepeatStart:
                    return "RepeatEnd has no matching RepeatStart.";
            }
        }

        return open.Count == 0 ? null : $"{open.Peek()} is never closed.";
    }
}

[System.Text.Json.Serialization.JsonConverter(typeof(JsonStringEnumConverter<CompanionOperation>))]
public enum CompanionOperation
{
    CreateGroup,
    RenameGroup,
    DeleteGroup,
    SetMaster,
    AddCompanion,
    RemoveCompanion,
    Follow,
    Pause,
    Resume,
    Stop,
    Start
}

public sealed record RulesSummary(bool Enabled, string WhenNoneMatches, string FixedProfile, bool RememberState, IReadOnlyList<RuleSummary> Rules);

public sealed record RuleSummary(int Rule, string Process, string TitleContains, string Profile, string Workspace, int? Page, int? DialPage,
    int? LeftDialPage, int? RightDialPage, int Priority, bool OnProgramStart);

public sealed record CompanionsSummary(IReadOnlyList<CompanionGroupSummary> Groups, IReadOnlyList<CompanionDeckSummary> Decks);

public sealed record CompanionGroupSummary(string Id, string Name, string Master, IReadOnlyList<string> Companions, string FollowPages,
    bool FollowFolders, bool FollowBackgrounds, bool Paused, bool Stopped);

public sealed record CompanionDeckSummary(string Key, string Name, bool Online, string Role, bool CanJoin);

public sealed record MacroSummary(string Name, string Mode, string Steps);
