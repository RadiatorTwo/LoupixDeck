using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LoupixDeck.Localization;
using LoupixDeck.Models;
using LoupixDeck.Utils;

namespace LoupixDeck.ViewModels;

/// <summary>
/// One CT wheel mode in the settings' page list (issue #743): its name and a round thumbnail of its
/// background, kept current while the background or the name is edited. Dispose it when the list is
/// rebuilt, so it lets go of the wheel mode.
/// </summary>
public sealed class WheelBackgroundRow : ObservableObject, IDisposable
{
    private readonly int _number;
    private readonly int _size;
    private readonly PreviewBitmapBuffer _thumbnail = new();

    public WheelBackgroundRow(RotaryButton wheel, int number, int size)
    {
        Wheel = wheel;
        _number = number;
        _size = size > 0 ? size : 240;
        Wheel.WheelBackground.Changed += OnBackgroundChanged;
        Wheel.PropertyChanged += OnWheelPropertyChanged;
    }

    public RotaryButton Wheel { get; }

    /// <summary>The mode's label, or its number when it has none.</summary>
    public string Name => string.IsNullOrWhiteSpace(Wheel.DisplayText)
        ? Loc.Tr("Settings_WheelModeNumberFmt", _number)
        : Wheel.DisplayText;

    public bool HasBackground => Wheel.WheelBackground.HasStill;

    /// <summary>The background baked at the wheel screen's size. Read it on the UI thread.</summary>
    public Avalonia.Media.Imaging.Bitmap Thumbnail =>
        _thumbnail.Show(BitmapHelper.GetOrBakeSlot(Wheel.WheelBackground, _size, _size));

    private void OnBackgroundChanged(object sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            OnPropertyChanged(nameof(Thumbnail));
            OnPropertyChanged(nameof(HasBackground));
        });

    private void OnWheelPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RotaryButton.DisplayText))
            Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(Name)));
    }

    public void Dispose()
    {
        Wheel.WheelBackground.Changed -= OnBackgroundChanged;
        Wheel.PropertyChanged -= OnWheelPropertyChanged;
        _thumbnail.Dispose();
    }
}
