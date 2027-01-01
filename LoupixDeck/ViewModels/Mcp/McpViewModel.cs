using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LoupixDeck.Localization;
using LoupixDeck.Services.Mcp;
using LoupixDeck.Utils;
using LoupixDeck.ViewModels.Base;

namespace LoupixDeck.ViewModels.Mcp;

/// <summary>The settings page that turns the MCP server on and shows how to connect an agent.</summary>
public sealed partial class McpViewModel : ViewModelBase, IDisposable
{
    private readonly IMcpServerService _service;

    public McpViewModel(IMcpServerService service)
    {
        _service = service;
        PortText = service.Port.ToString(CultureInfo.InvariantCulture);
        _service.Changed += OnServiceChanged;
    }

    public bool IsAllowed
    {
        get => _service.State != McpServerState.Off;
        set
        {
            if (value != IsAllowed)
                _ = _service.SetEnabledAsync(value);
        }
    }

    public bool IsRunning => _service.State == McpServerState.Running;
    public bool IsFailed => _service.State == McpServerState.Failed;

    public string StateText => Loc.Tr(_service.State switch
    {
        McpServerState.Starting => "RemoteDecks_StateStarting",
        McpServerState.Running => "RemoteDecks_StateRunning",
        McpServerState.Failed => "RemoteDecks_StateFailed",
        _ => "RemoteDecks_StateOff"
    });

    public string ErrorText => !IsFailed ? null
        : _service.PortInUse ? Loc.Tr("RemoteDecks_PortInUse", _service.Port)
        : Loc.Tr("Mcp_StartFailed", _service.Error);

    public bool IsPaused => _service.PausedUntil(McpPause.Assignments) != null;

    public string PausedText => PauseText("Mcp_Paused", McpPause.Assignments);

    [RelayCommand]
    private void EndPause() => _service.EndPause(McpPause.Assignments);

    public bool IsPressPaused => _service.PausedUntil(McpPause.Presses) != null;

    public string PressPausedText => PauseText("Mcp_PressPaused", McpPause.Presses);

    [RelayCommand]
    private void EndPressPause() => _service.EndPause(McpPause.Presses);

    private string PauseText(string key, McpPause pause) =>
        _service.PausedUntil(pause) is { } until ? Loc.Tr(key, until.ToLocalTime().ToString("t", CultureInfo.CurrentCulture)) : null;

    public string Address => _service.Address;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyPortCommand))]
    [NotifyPropertyChangedFor(nameof(IsPortInvalid))]
    public partial string PortText { get; set; }

    public bool IsPortInvalid => !TryGetPort(out _);

    private bool CanApplyPort => TryGetPort(out int port) && port != _service.Port;

    [RelayCommand(CanExecute = nameof(CanApplyPort))]
    private Task ApplyPort() => TryGetPort(out int port) ? _service.SetPortAsync(port) : Task.CompletedTask;

    private bool TryGetPort(out int port) =>
        int.TryParse(PortText, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is >= 1024 and <= 65535;

    /// <summary>"Copied" or that the token is new, below the buttons.</summary>
    [ObservableProperty]
    public partial string Status { get; private set; }

    [RelayCommand]
    private Task CopyClaudeCommand() => Copy(
        $"claude mcp add --transport http loupixdeck {_service.Address} --header \"Authorization: Bearer {_service.Token}\"");

    [RelayCommand]
    private Task CopyAddress() => Copy(_service.Address);

    [RelayCommand]
    private Task CopyToken() => Copy(_service.Token);

    [RelayCommand]
    private async Task RenewToken()
    {
        await _service.RenewTokenAsync();
        Status = Loc.Tr("Mcp_TokenRenewed");
    }

    private async Task Copy(string text)
    {
        if (await ClipboardHelper.SetTextAsync(text))
            Status = Loc.Tr("Mcp_Copied");
    }

    private void OnServiceChanged() => Dispatcher.UIThread.Post(() =>
    {
        OnPropertyChanged(nameof(IsAllowed));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(PausedText));
        OnPropertyChanged(nameof(IsPressPaused));
        OnPropertyChanged(nameof(PressPausedText));
        OnPropertyChanged(nameof(Address));
        ApplyPortCommand.NotifyCanExecuteChanged();
    });

    public void Dispose() => _service.Changed -= OnServiceChanged;
}
