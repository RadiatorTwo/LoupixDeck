using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LoupixDeck.Localization;
using LoupixDeck.Models;
using LoupixDeck.Models.Layers;
using LoupixDeck.Utils;
using LoupixDeck.ViewModels;
using LoupixDeck.ViewModels.Base;

namespace LoupixDeck.Views;

public partial class TouchButtonSettings : Window
{
    private enum DragMode { None, Move, Handle }

    private DragMode _dragMode = DragMode.None;

    /// <summary>The layers a move drag moves, with their positions when it started (issue #679).</summary>
    private readonly List<(LayerBase Layer, int StartX, int StartY)> _moveStarts = [];

    /// <summary>
    /// The layer of a multiple selection that was pressed; it becomes the only selected layer
    /// when the press ends without dragging, as in a file manager.
    /// </summary>
    private LayerBase _collapseOnRelease;
    private Point _dragStartCanvas;

    // Move-drag state
    private int _startPosX, _startPosY;

    // Device-pixel origin of the layer's display rect when its position offset is 0,
    // captured at move-drag start so snap-to-grid can align the rect's top-left edge.
    private double _moveBaseLeftDev, _moveBaseTopDev;
    private bool _moveHasBase;

    // Handle-drag state (resize / crop). signX/signY encode which edges this
    // handle moves: -1 left/top, +1 right/bottom, 0 none.
    private int _handleSignX, _handleSignY;
    private bool _isImageLayer;

    // Display rect of the layer in device-pixel space, captured at drag start.
    // This is the rectangle the renderer draws into (after Fit + Scale + Position).
    private double _startDrawX, _startDrawY, _startDstW, _startDstH;

    // Source-rect of the image layer (resolved — i.e. full image if SourceRect was Empty).
    private float _startSrcLeft, _startSrcTop, _startSrcRight, _startSrcBottom;
    private int _bmpWidth, _bmpHeight;

    private double _startScaleX, _startScaleY;
    private int _startBoxW, _startBoxH;

    // ───────── Command-chain drag state ─────────

    // Command-card currently reordered via its drag handle; null when idle. The
    // owning chip list + slot are captured so a reorder targets the right segment.
    private CommandSegment _draggedSegment;
    private ItemsControl _dragList;
    private CommandSequenceSlot _dragSlot;
    private Point _segmentDragStart;
    private bool _segmentDragging;

    // Chip lists already hooked for connector-visibility upkeep (one per realized strip).
    private readonly HashSet<ItemsControl> _hookedChipLists = [];

    // Last observed preview content size, so zoom (which changes it) recenters the view
    // while panning (which doesn't) is left alone.
    private Size _lastPreviewExtent;

    // Height bounds of the "Behavior for State" panel. Within them it only gets the height
    // the left panel doesn't need (#507); below the minimum the left panel scrolls instead.
    private const double BehaviorPanelMaxHeight = 320;
    private const double BehaviorPanelMinHeight = 140;

    // The command being dragged from the picker into a sequence strip; null when idle.
    // The picker owns the pointer capture and threshold; this window positions the ghost
    // and per-strip drop marker and inserts on release over a strip.
    private MenuEntry _pickerDragEntry;

    // An application row pressed in the Apps tab: armed on press, dragging once the pointer moved
    // past the threshold, inserted into the sequence strip it is released over.
    private const double AppDragThreshold = 5;
    private ViewModels.AppRowViewModel _appDragRow;
    private Point _appDragStart;
    private bool _appDragging;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        // Clamp the start height to the screen so the whole dialog fits without an outer
        // scrollbar: tall on large displays (WQHD+), shorter on 1080p. The window stays
        // resizable from there — the top area (star-sized row) absorbs the difference.
        // Scaling converts the physical working area to DIPs (the unit layout expects).
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen == null) return;

        var available = (screen.WorkingArea.Height / screen.Scaling) - 48;
        MaxHeight = available;
        Height = Math.Max(MinHeight, Math.Min(Height, available));

        // Re-center after the resize settles (the initial center used the old size).
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            var s = Screens.ScreenFromWindow(this) ?? Screens.Primary;
            if (s == null) return;
            var wa = s.WorkingArea;
            var w = (int)(Bounds.Width * s.Scaling);
            var h = (int)(Bounds.Height * s.Scaling);
            Position = new PixelPoint(wa.X + ((wa.Width - w) / 2), wa.Y + ((wa.Height - h) / 2));
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    public TouchButtonSettings()
    {
        InitializeComponent();

        // Copy and paste of single commands and whole sequences (issue #684).
        Utils.CommandChainMenu.Attach(this);

        // Re-evaluate which chips start a wrapped row (and thus shouldn't draw a
        // leading arrow) after every layout pass — covers adds, removes, reorders
        // and window/strip resizes that re-wrap the sequence.
        // Feed the preview viewport size to the VM so "Fit" can scale to the available space.
        PreviewScroll.SizeChanged += (_, _) =>
        {
            if (DataContext is TouchButtonSettingsViewModel vm)
                vm.SetViewport(PreviewScroll.Bounds.Width, PreviewScroll.Bounds.Height);
        };

        // Re-center the preview whenever the zoom changes the content size. Zoom changes the
        // Extent (content grows/shrinks); panning only changes the Offset — so recentering on
        // Extent changes keeps zoom anchored on the canvas center without fighting user pans.
        PreviewScroll.LayoutUpdated += (_, _) =>
        {
            if (PreviewScroll.Extent == _lastPreviewExtent) return;
            _lastPreviewExtent = PreviewScroll.Extent;
            CenterPreview();
        };

        RootGrid.LayoutUpdated += (_, _) => UpdateBehaviorPanelMaxHeight();

        // Clicking anywhere inside a sequence strip makes it the double-click-append
        // target. Tunnel so it fires even when a child (button, chip grip) handles the
        // press itself.
        AddHandler(PointerPressedEvent, OnAnyPointerPressed, RoutingStrategies.Tunnel);

        // Copy/cut/paste/delete of the selected layer (issue #583).
        AddHandler(KeyDownEvent, OnLayerShortcutKeyDown, RoutingStrategies.Bubble);

        // Arrow keys nudge the selected layer (issue #623). Tunnel, so the layer list and the
        // preview scroller don't consume the keys for selection or scrolling first.
        AddHandler(KeyDownEvent, OnLayerNudgeKeyDown, RoutingStrategies.Tunnel);

        // Ctrl +/- and Ctrl 0 zoom the preview, Ctrl + mouse wheel anywhere in the window too, as in
        // the main window (issue #645). Tunnel, so the wheel is ours before a scroller pans with it.
        AddHandler(KeyDownEvent, OnZoomKeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerWheelChangedEvent, OnZoomWheel, RoutingStrategies.Tunnel);

        // Card-based command picker → sequence-strip assignment (issue #171).
        PickerControl.CommandActivated += Picker_CommandActivated;
        PickerControl.CommandDragStarted += Picker_CommandDragStarted;
        PickerControl.CommandDragMoved += Picker_CommandDragMoved;
        PickerControl.CommandDragReleased += Picker_CommandDragReleased;

        // Apps tab → sequence-strip assignment, the same gesture as the command picker's.
        AppListBox.AddHandler(PointerPressedEvent, AppList_PointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AppListBox.AddHandler(PointerMovedEvent, AppList_PointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AppListBox.AddHandler(PointerReleasedEvent, AppList_PointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        // Only the list's own capture counts: a row losing the press capture to the list is the drag starting.
        AppListBox.AddHandler(PointerCaptureLostEvent, (_, e) =>
        {
            if (ReferenceEquals(e.Source, AppListBox)) EndAppDrag();
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        DataContextChanged += (_, _) =>
        {
            if (DataContext is TouchButtonSettingsViewModel vm)
            {
                vm.StateReleaseRequested -= OnStateReleaseRequested;
                vm.StateReleaseRequested += OnStateReleaseRequested;
                vm.TextEditRequested -= OnTextEditRequested;
                vm.TextEditRequested += OnTextEditRequested;
                vm.LayerSelectionChanged -= OnLayerSelectionChanged;
                vm.LayerSelectionChanged += OnLayerSelectionChanged;
            }
        };

        LayerList.SelectionChanged += LayerList_SelectionChanged;

        Closing += (_, _) =>
        {
            if (DataContext is IDialogViewModel vm && !vm.DialogResult.Task.IsCompleted)
            {
                vm.DialogResult.TrySetResult(new DialogResult(false));
            }

            if (DataContext is TouchButtonSettingsViewModel tbvm)
            {
                tbvm.Cleanup();
            }
        };
    }

    /// <summary>
    /// The command that owned this button's states was removed or replaced — ask whether the
    /// generated states stay as ordinary editable states or go away.
    /// </summary>
    private async void OnStateReleaseRequested(object sender, StateReleaseRequest e)
    {
        if (DataContext is not TouchButtonSettingsViewModel vm) return;

        bool keep = await ConfirmDialogHelper.AskKeepDiscardAsync(
            this,
            Loc.Tr("Confirm_ButtonStatesTitle"),
            Loc.Tr("Confirm_ButtonStatesMessage", e.OwnerDisplayName),
            Loc.Tr("Confirm_KeepStates"),
            Loc.Tr("Confirm_DiscardStates"));

        vm.CompleteStateRelease(keep);
    }

    private async void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not TouchButtonSettingsViewModel vm) return;

        var confirmed = await ConfirmDialogHelper.AskYesNoAsync(
            this,
            Loc.Tr("Confirm_ResetButtonTitle"),
            Loc.Tr("Confirm_ResetButtonMessage"));

        if (!confirmed) return;

        Closed += (_, _) => vm.ClearButton();
        Close();
    }

    // ───────── Command chain: active slot / remove / reorder / drag-insert ─────────

    /// <summary>Clicking anywhere inside a sequence strip makes it the double-click target.</summary>
    /// <summary>
    /// Caps the "Behavior for State" panel so the main area keeps the height the left panel
    /// needs: all its sections plus the whole Layers list (at least its minimum height).
    /// The left panel's content sits in a scroll viewer, so its desired size is its natural
    /// height and doesn't depend on this cap; the update converges in one extra pass.
    /// </summary>
    private void UpdateBehaviorPanelMaxHeight()
    {
        Control layerList = LayerListHost.Child;
        if (layerList == null) return;

        double chrome = LeftPanel.Bounds.Height - LeftPanelScroll.Bounds.Height;
        double listHeight = Math.Max(LayerListHost.MinHeight, layerList.DesiredSize.Height);
        double leftPanelHeight = chrome + LeftPanelContent.DesiredSize.Height
                                 - LayerListHost.DesiredSize.Height + listHeight;
        double available = RootGrid.Bounds.Height - leftPanelHeight - BehaviorPanel.Margin.Top;
        double maxHeight = Math.Clamp(available, BehaviorPanelMinHeight, BehaviorPanelMaxHeight);

        if (Math.Abs(BehaviorPanel.MaxHeight - maxHeight) > 0.5)
            BehaviorPanel.MaxHeight = maxHeight;
    }

    private void OnAnyPointerPressed(object sender, PointerPressedEventArgs e)
    {
        if (DataContext is not TouchButtonSettingsViewModel vm)
            return;

        var visual = e.Source as Visual;
        while (visual != null)
        {
            if (visual is Control { DataContext: CommandSequenceSlot slot })
            {
                vm.SetActiveSlot(slot);
                return;
            }

            visual = visual.GetVisualParent();
        }
    }

    /// <summary>Hooks a realized strip's chip list for connector-visibility upkeep.</summary>
    private void SlotChipList_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ItemsControl list || !_hookedChipLists.Add(list))
            return;

        list.LayoutUpdated += (_, _) => UpdateConnectorVisibility(list);
    }

    private void RemoveCommand_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: CommandSegment segment } button &&
            ResolveSlot(button) is { } slot)
        {
            slot.RemoveSegment(segment);
        }
    }

    // Live reorder of chain cards — the drag handle captures the pointer onto the
    // owning (stable) ItemsControl, then every move maps the pointer to a target
    // index and moves the card within its slot immediately.

    private void CommandDragHandle_PointerPressed(object sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: CommandSegment segment } control)
            return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        var list = control.FindAncestorOfType<ItemsControl>();
        if (list == null)
            return;

        _draggedSegment = segment;
        _dragList = list;
        _dragSlot = list.DataContext as CommandSequenceSlot;
        _segmentDragStart = e.GetPosition(this);
        _segmentDragging = false;
        e.Pointer.Capture(list);
        e.Handled = true;
    }

    private void CommandList_PointerMoved(object sender, PointerEventArgs e)
    {
        if (_draggedSegment == null || _dragList == null)
            return;

        if (!_segmentDragging)
        {
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - _segmentDragStart.X) < 4 && Math.Abs(p.Y - _segmentDragStart.Y) < 4)
                return;

            _segmentDragging = true;
            _draggedSegment.IsDragging = true;
            ShowDragGhost(_draggedSegment.DisplayName);
        }

        UpdateDragGhost(e);
        UpdateDropMarker(_dragList, FindDropIndex(_dragList, e));
    }

    private void CommandList_PointerReleased(object sender, PointerReleasedEventArgs e)
    {
        if (_segmentDragging && _draggedSegment != null && _dragList != null && _dragSlot != null)
        {
            var from = _dragSlot.Commands.IndexOf(_draggedSegment);
            if (from >= 0)
            {
                // Drop index counts slots in the full list; account for the
                // dragged item being removed from before the target first.
                var dropIndex = FindDropIndex(_dragList, e);
                var to = dropIndex > from ? dropIndex - 1 : dropIndex;
                _dragSlot.MoveSegment(from, to);
            }
        }

        EndCommandDrag(e.Pointer);
    }

    private void CommandList_PointerCaptureLost(object sender, PointerCaptureLostEventArgs e)
        => EndCommandDrag(null);

    private void EndCommandDrag(IPointer pointer)
    {
        if (_draggedSegment == null)
            return;

        _draggedSegment.IsDragging = false;
        _draggedSegment = null;
        _dragList = null;
        _dragSlot = null;
        _segmentDragging = false;
        HideDragGhost();
        HideDropMarker();
        pointer?.Capture(null);
    }

    /// <summary>Insertion index (0..count) for the pointer over <paramref name="list"/>,
    /// in reading order over the wrapped chip rows: a chip counts as "after" the pointer
    /// if it sits on a lower row, or on the same row past its midpoint. The first such
    /// chip is the slot; if none, the drop appends at the end.</summary>
    private static int FindDropIndex(ItemsControl list, PointerEventArgs e)
    {
        var count = list.ItemCount;
        for (var i = 0; i < count; i++)
        {
            if (list.ContainerFromIndex(i) is not Control container)
                continue;

            var p = e.GetPosition(container);
            if (p.Y < 0)
                return i;
            if (p.Y <= container.Bounds.Height && p.X < container.Bounds.Width / 2)
                return i;
        }

        return count;
    }

    /// <summary>Places the vertical insertion bar at the left edge of the chip at
    /// <paramref name="dropIndex"/> (or the right edge of the last chip when appending)
    /// in <paramref name="list"/>, translated into the overlay canvas.</summary>
    private void UpdateDropMarker(ItemsControl list, int dropIndex)
    {
        var count = list.ItemCount;
        if (count == 0)
        {
            HideDropMarker();
            return;
        }

        var trailing = dropIndex >= count;
        var index = trailing ? count - 1 : dropIndex;
        if (list.ContainerFromIndex(index) is not Control container)
        {
            HideDropMarker();
            return;
        }

        var edgeX = trailing ? container.Bounds.Width : 0.0;
        var origin = container.TranslatePoint(new Point(edgeX, 0), DragGhostLayer);
        if (origin == null)
        {
            HideDropMarker();
            return;
        }

        DropMarker.Height = container.Bounds.Height;
        Canvas.SetLeft(DropMarker, origin.Value.X - 1.5);
        Canvas.SetTop(DropMarker, origin.Value.Y);
        DropMarker.IsVisible = true;
    }

    private void HideDropMarker() => DropMarker.IsVisible = false;

    /// <summary>
    /// Hides the leading connector arrow on the first chip of each wrapped row of
    /// <paramref name="list"/>, so it never dangles at a row's left edge. The arrow's
    /// gutter has a fixed width, so toggling the glyph never re-packs the chips —
    /// row assignments stay stable and this converges instead of oscillating.
    /// </summary>
    private static void UpdateConnectorVisibility(ItemsControl list)
    {
        var count = list.ItemCount;
        var prevY = double.NaN;

        for (var i = 0; i < count; i++)
        {
            if (list.ContainerFromIndex(i) is not Control container)
                continue;

            // Chips on the same row share a top (Y); a larger Y means a new row.
            var y = container.Bounds.Y;
            var rowStart = double.IsNaN(prevY) || y > prevY + 0.5;
            if (container.DataContext is CommandSegment segment)
                segment.ShowConnector = i > 0 && !rowStart;

            prevY = y;
        }
    }

    // Drag a command from the picker into a sequence strip. The picker owns the pointer
    // capture and threshold; this window tracks the ghost and per-strip drop marker and
    // inserts on release into whichever strip it's over.

    private void Picker_CommandActivated(object sender, MenuEntry entry)
    {
        if (entry != null && DataContext is TouchButtonSettingsViewModel vm)
            vm.InsertCommand(entry);
    }

    private void Picker_CommandDragStarted(object sender, CommandDragEventArgs e)
    {
        _pickerDragEntry = e.Entry;
        ShowDragGhost(e.Entry?.Name);
        Picker_CommandDragMoved(sender, e);
    }

    private void Picker_CommandDragMoved(object sender, CommandDragEventArgs e)
    {
        if (_pickerDragEntry == null)
            return;

        UpdateSlotDropUi(e.Pointer);
    }

    /// <summary>Moves the drag ghost and highlights the sequence strip (and insertion point) under the pointer.</summary>
    private void UpdateSlotDropUi(PointerEventArgs e)
    {
        UpdateDragGhost(e);

        // Over the preview the drop appends to the sequence of the key, or of the strip's tap zone
        // under the pointer; that zone is framed on the preview and its strip lights up below.
        if (PreviewSlotUnderPointer(e) is { } preview)
        {
            ShowPreviewDropZone(preview.Zone);
            foreach (var (zone, list) in SlotStrips())
                zone.Classes.Set("drop-active", ReferenceEquals(list.DataContext, preview.Slot));
            HideDropMarker();
            return;
        }

        PreviewDropZone.IsVisible = false;

        var target = StripUnderPointer(e);
        foreach (var (zone, _) in SlotStrips())
            zone.Classes.Set("drop-active", target.HasValue && ReferenceEquals(zone, target.Value.Zone));

        if (target.HasValue)
            UpdateDropMarker(target.Value.List, FindDropIndex(target.Value.List, e));
        else
            HideDropMarker();
    }

    /// <summary>
    /// The sequence a drop on the preview goes to, and the part of the preview it stands for (in
    /// <c>EditorRoot</c> coordinates): the key's own sequence and the whole frame, or on a FreeDraw
    /// strip the tap zone under the pointer. Null when the pointer is not over the visible frame.
    /// </summary>
    private (CommandSequenceSlot Slot, Rect Zone)? PreviewSlotUnderPointer(PointerEventArgs e)
    {
        if (DataContext is not TouchButtonSettingsViewModel vm || vm.CommandSlots.Count == 0 || !vm.ShowCommandArea)
            return null;

        // Only the part of the canvas the scroll viewer actually shows takes a drop.
        var view = e.GetPosition(PreviewScroll);
        if (view.X < 0 || view.Y < 0 || view.X > PreviewScroll.Bounds.Width || view.Y > PreviewScroll.Bounds.Height)
            return null;

        var pos = e.GetPosition(EditorRoot);
        var frame = new Rect(vm.FrameOffsetX, vm.FrameOffsetY, vm.FrameWidth, vm.FrameHeight);
        if (!frame.Contains(pos))
            return null;

        // On the wheel a drop presses: the segment under the pointer of a split wheel (its part of
        // the frame is not framed separately), or the wheel's single press.
        if (vm.IsWheelCanvas)
            return vm.WheelDropSlotAt(pos.X, pos.Y) is { } press ? (press, frame) : null;

        if (!vm.IsSegmentCommandMode)
            return (vm.CommandSlots[0], frame);

        // The strip's sequences are its tap zones, top to bottom, in equal thirds.
        var count = vm.CommandSlots.Count;
        var height = frame.Height / count;
        var segment = Math.Clamp((int)((pos.Y - frame.Y) / height), 0, count - 1);
        return (vm.CommandSlots[segment], new Rect(frame.X, frame.Y + (segment * height), frame.Width, height));
    }

    private void ShowPreviewDropZone(Rect zone)
    {
        Canvas.SetLeft(PreviewDropZone, zone.X);
        Canvas.SetTop(PreviewDropZone, zone.Y);
        PreviewDropZone.Width = zone.Width;
        PreviewDropZone.Height = zone.Height;
        PreviewDropZone.IsVisible = true;
    }

    /// <summary>Hides the drag ghost, the insertion marker and every strip highlight.</summary>
    private void ClearSlotDropUi()
    {
        HideDragGhost();
        HideDropMarker();
        PreviewDropZone.IsVisible = false;
        foreach (var (zone, _) in SlotStrips())
            zone.Classes.Set("drop-active", false);
    }

    private void Picker_CommandDragReleased(object sender, CommandDragEventArgs e)
    {
        // A dial command group dropped anywhere on the wheel's strips or preview fills all its
        // gestures at once, as in the dial editor.
        if (_pickerDragEntry?.RotaryGroup is { Count: > 0 } &&
            DataContext is TouchButtonSettingsViewModel { IsWheelCanvas: true } wheelVm)
        {
            if (PreviewSlotUnderPointer(e.Pointer) != null || StripUnderPointer(e.Pointer) != null)
                wheelVm.InsertCommand(_pickerDragEntry);
        }
        else if (_pickerDragEntry != null && PreviewSlotUnderPointer(e.Pointer) is { } preview)
        {
            preview.Slot.InsertCommandAt(_pickerDragEntry, preview.Slot.Commands.Count);
        }
        else if (_pickerDragEntry != null && StripUnderPointer(e.Pointer) is { } target &&
            target.List.DataContext is CommandSequenceSlot slot)
        {
            slot.InsertCommandAt(_pickerDragEntry, FindDropIndex(target.List, e.Pointer));
        }

        _pickerDragEntry = null;
        ClearSlotDropUi();
    }

    // Double-click or drag an application from the Apps tab into a sequence strip.

    private void AppList_DoubleTapped(object sender, TappedEventArgs e)
    {
        if (DataContext is TouchButtonSettingsViewModel vm && AppRowUnder(e.Source as Visual) is { } row)
            _ = vm.InsertApplicationAsync(row.App);
    }

    private static ViewModels.AppRowViewModel AppRowUnder(Visual source)
        => source?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as ViewModels.AppRowViewModel;

    private void AppList_PointerPressed(object sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(AppListBox).Properties.IsLeftButtonPressed || e.ClickCount > 1) return;

        _appDragRow = AppRowUnder(e.Source as Visual);
        _appDragStart = e.GetPosition(this);
        _appDragging = false;
    }

    private void AppList_PointerMoved(object sender, PointerEventArgs e)
    {
        if (_appDragRow == null) return;

        if (!e.GetCurrentPoint(AppListBox).Properties.IsLeftButtonPressed)
        {
            EndAppDrag();
            return;
        }

        if (!_appDragging)
        {
            var pos = e.GetPosition(this);
            if (Math.Abs(pos.X - _appDragStart.X) < AppDragThreshold &&
                Math.Abs(pos.Y - _appDragStart.Y) < AppDragThreshold)
                return;

            // Captured so the moves keep coming once the pointer leaves the list for a strip.
            _appDragging = true;
            e.Pointer.Capture(AppListBox);
            ShowDragGhost(_appDragRow.Name);
        }

        UpdateSlotDropUi(e);
    }

    private void AppList_PointerReleased(object sender, PointerReleasedEventArgs e)
    {
        if (_appDragging && _appDragRow != null && DataContext is TouchButtonSettingsViewModel vm)
        {
            if (PreviewSlotUnderPointer(e) is { } preview)
                _ = vm.InsertApplicationAsync(_appDragRow.App, preview.Slot);
            else if (StripUnderPointer(e) is { } target && target.List.DataContext is CommandSequenceSlot slot)
                _ = vm.InsertApplicationAsync(_appDragRow.App, slot, FindDropIndex(target.List, e));
        }

        if (_appDragging)
            e.Pointer.Capture(null);
        EndAppDrag();
    }

    private void EndAppDrag()
    {
        if (_appDragging)
            ClearSlotDropUi();

        _appDragRow = null;
        _appDragging = false;
    }

    private void ShowDragGhost(string label)
    {
        DragGhostText.Text = label ?? string.Empty;
        DragGhostLayer.IsVisible = true;
    }

    private void UpdateDragGhost(PointerEventArgs e)
    {
        if (!DragGhostLayer.IsVisible)
            return;

        // Offset from the cursor so the ghost doesn't sit under the pointer.
        var pos = e.GetPosition(DragGhostLayer);
        Canvas.SetLeft(DragGhost, pos.X + 14);
        Canvas.SetTop(DragGhost, pos.Y + 10);
    }

    private void HideDragGhost() => DragGhostLayer.IsVisible = false;

    /// <summary>Resolves the <see cref="CommandSequenceSlot"/> that owns a chip control
    /// by walking up to its <see cref="ItemsControl"/>.</summary>
    private static CommandSequenceSlot ResolveSlot(Control control)
        => control.FindAncestorOfType<ItemsControl>()?.DataContext as CommandSequenceSlot;

    /// <summary>The realized sequence strips: each slot's chip list paired with the
    /// strip Border that contains it. Enumerated from the live visual tree because the
    /// strips are generated by an ItemsControl over the slots (1 or 3 of them).</summary>
    private IEnumerable<(Border Zone, ItemsControl List)> SlotStrips()
    {
        foreach (var list in SlotsHost.GetVisualDescendants().OfType<ItemsControl>())
        {
            if (list.DataContext is not CommandSequenceSlot)
                continue;
            if (list.FindAncestorOfType<Border>() is { } zone)
                yield return (zone, list);
        }
    }

    /// <summary>The strip whose Border currently contains the pointer, or null.</summary>
    private (Border Zone, ItemsControl List)? StripUnderPointer(PointerEventArgs e)
    {
        foreach (var (zone, list) in SlotStrips())
        {
            var pos = e.GetPosition(zone);
            if (pos.X >= 0 && pos.Y >= 0 &&
                pos.X <= zone.Bounds.Width && pos.Y <= zone.Bounds.Height)
            {
                return (zone, list);
            }
        }

        return null;
    }

    /// <summary>Centers the zoomable preview content in the ScrollViewer so zooming grows
    /// from the canvas center, not the top-left. No-op while content fits (Offset clamps to 0
    /// and the centered LayoutTransformControl handles alignment).</summary>
    private void CenterPreview()
    {
        var extent = PreviewScroll.Extent;
        var viewport = PreviewScroll.Viewport;
        var x = Math.Max(0, (extent.Width - viewport.Width) / 2);
        var y = Math.Max(0, (extent.Height - viewport.Height) / 2);
        PreviewScroll.Offset = new Vector(x, y);
    }

    private async void ChangeSymbol_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is TouchButtonSettingsViewModel vm)
            await vm.ChangeSelectedSymbolAsync();
    }

    private void Editor_PointerExited(object sender, PointerEventArgs e)
    {
        if (DataContext is TouchButtonSettingsViewModel vm)
            vm.ClearWheelHover();
    }

    private void OnZoomKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.Control || DataContext is not TouchButtonSettingsViewModel vm)
            return;

        System.Windows.Input.ICommand command = e.Key switch
        {
            Key.OemPlus or Key.Add => vm.ZoomInCommand,
            Key.OemMinus or Key.Subtract => vm.ZoomOutCommand,
            Key.D0 or Key.NumPad0 => vm.ResetZoomCommand,
            _ => null
        };
        if (command == null) return;

        command.Execute(null);
        e.Handled = true;
    }

    private void OnZoomWheel(object sender, PointerWheelEventArgs e)
    {
        if ((e.KeyModifiers & KeyModifiers.Control) == 0 || e.Delta.Y == 0 ||
            DataContext is not TouchButtonSettingsViewModel vm)
            return;

        vm.ZoomByWheel(e.Delta.Y);
        e.Handled = true;
    }

    /// <summary>Right-click on a row of the layer list: selects that layer and opens its menu.</summary>
    private static readonly KeyGesture CopyGesture = new(Key.C, KeyModifiers.Control);
    private static readonly KeyGesture CutGesture = new(Key.X, KeyModifiers.Control);
    private static readonly KeyGesture PasteGesture = new(Key.V, KeyModifiers.Control);
    private static readonly KeyGesture DeleteGesture = new(Key.Delete);
    private static readonly KeyGesture UndoGesture = new(Key.Z, KeyModifiers.Control);
    private static readonly KeyGesture RedoGesture = new(Key.Z, KeyModifiers.Control | KeyModifiers.Shift);
    private static readonly KeyGesture RedoAltGesture = new(Key.Y, KeyModifiers.Control);

    /// <summary>
    /// Ctrl+C / Ctrl+X / Ctrl+V / Delete act on the selected layer, the same gestures as for buttons
    /// in the main window; Ctrl+Z undoes and Ctrl+Shift+Z / Ctrl+Y redo (issue #622). Not while a
    /// text field has focus: its own text editing wins, also when it
    /// leaves the key unhandled (Delete at the end of the text).
    /// </summary>
    private void OnLayerShortcutKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || DataContext is not TouchButtonSettingsViewModel vm) return;
        if (FocusManager?.GetFocusedElement() is Visual focused && focused.FindAncestorOfType<TextBox>(includeSelf: true) != null)
            return;

        System.Windows.Input.ICommand command =
            CopyGesture.Matches(e) ? vm.CopyLayerCommand :
            CutGesture.Matches(e) ? vm.CutLayerCommand :
            PasteGesture.Matches(e) ? vm.PasteLayerCommand :
            DeleteGesture.Matches(e) ? vm.DeleteLayerKeyCommand :
            UndoGesture.Matches(e) ? vm.History?.UndoCommand :
            RedoGesture.Matches(e) || RedoAltGesture.Matches(e) ? vm.History?.RedoCommand :
            null;
        if (command == null) return;

        command.Execute(null);
        e.Handled = true;
    }

    /// <summary>
    /// Arrow keys move the selected layer by one device pixel, Shift+arrow by ten. With snap-to-grid
    /// on, the layer jumps to the next grid line instead. Only while the focus is on the preview or
    /// the layer list (or nowhere), so arrows keep working in every other control.
    /// </summary>
    private void OnLayerNudgeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || DataContext is not TouchButtonSettingsViewModel vm) return;
        if (!vm.CanEditCanvas || vm.SelectedLayer is not { } layer || vm.ButtonData == null) return;
        if (e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return;

        (int dirX, int dirY) = e.Key switch
        {
            Key.Left => (-1, 0),
            Key.Right => (1, 0),
            Key.Up => (0, -1),
            Key.Down => (0, 1),
            _ => (0, 0)
        };
        if (dirX == 0 && dirY == 0) return;

        if (FocusManager?.GetFocusedElement() is Visual focused &&
            !LayerList.IsVisualAncestorOf(focused) && !ReferenceEquals(focused, LayerList) &&
            !PreviewScroll.IsVisualAncestorOf(focused) && !ReferenceEquals(focused, PreviewScroll) &&
            !ReferenceEquals(focused, this))
            return;

        // The primary layer sets the step; the others of a multiple selection move with it.
        int dx;
        int dy;
        if (vm.SnapToGrid && TryGetMoveBase(vm, layer, out double baseLeft, out double baseTop))
        {
            const int step = TouchButtonSettingsViewModel.GridStepDevice;
            dx = dirX != 0 ? SnapStep(baseLeft, layer.PositionX, dirX, step) - layer.PositionX : 0;
            dy = dirY != 0 ? SnapStep(baseTop, layer.PositionY, dirY, step) - layer.PositionY : 0;
        }
        else
        {
            int step = (e.KeyModifiers & KeyModifiers.Shift) != 0 ? 10 : 1;
            dx = dirX * step;
            dy = dirY * step;
        }

        foreach (LayerBase moved in MovableSelection(vm))
        {
            moved.PositionX += dx;
            moved.PositionY += dy;
        }

        e.Handled = true;
    }

    /// <summary>The selected layers that move on the canvas: all but the wheel's segments row.</summary>
    private static List<LayerBase> MovableSelection(TouchButtonSettingsViewModel vm) =>
        vm.SelectedLayers.Where(l => l is not WheelSegmentsMarker).ToList();

    /// <summary>Set while the view itself writes the layer list's selection, so it is not read back.</summary>
    private bool _syncingLayerList;

    /// <summary>A Ctrl or Shift click in the layer list changed the selection: tell the view model.</summary>
    private void LayerList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingLayerList || DataContext is not TouchButtonSettingsViewModel vm) return;
        vm.SyncLayerSelectionFromList(LayerList.SelectedItems?.OfType<LayerBase>() ?? []);
    }

    /// <summary>
    /// The view model selected several layers at once (paste, ▲ / ▼, a Ctrl click on the
    /// preview): show the same set in the list. The primary layer is selected first, so the
    /// list's own selected item, bound to it, stays on it.
    /// </summary>
    private void OnLayerSelectionChanged(object sender, EventArgs e)
    {
        if (DataContext is not TouchButtonSettingsViewModel vm) return;

        IReadOnlyList<LayerBase> layers = vm.SelectedLayers;
        List<LayerBase> shown = LayerList.SelectedItems?.OfType<LayerBase>().ToList() ?? [];
        if (shown.Count == layers.Count && layers.All(shown.Contains) &&
            ReferenceEquals(LayerList.SelectedItem, vm.SelectedLayer))
            return;

        _syncingLayerList = true;
        try
        {
            Avalonia.Controls.Selection.ISelectionModel selection = LayerList.Selection;
            selection.BeginBatchUpdate();
            try
            {
                selection.Clear();
                foreach (LayerBase layer in layers.OrderBy(l => ReferenceEquals(l, vm.SelectedLayer) ? 0 : 1))
                {
                    int index = vm.LayerListItems?.IndexOf(layer) ?? -1;
                    if (index >= 0) selection.Select(index);
                }
            }
            finally
            {
                selection.EndBatchUpdate();
            }
        }
        finally
        {
            _syncingLayerList = false;
        }
    }

    /// <summary>
    /// Next position offset in <paramref name="dir"/> that puts the layer's edge on a grid line.
    /// An edge already off the grid lands on the nearest line in that direction.
    /// </summary>
    private static int SnapStep(double baseEdge, int position, int dir, int step)
    {
        double edge = baseEdge + position;
        double target = dir > 0
            ? (Math.Floor((edge / step) + 1e-6) + 1) * step
            : (Math.Ceiling((edge / step) - 1e-6) - 1) * step;
        return (int)Math.Round(target - baseEdge);
    }

    private void LayerList_ContextRequested(object sender, ContextRequestedEventArgs e)
    {
        if (DataContext is not TouchButtonSettingsViewModel vm) return;

        // Off a layer the menu only offers to paste one.
        LayerBase layer = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as LayerBase;
        // A row of a multiple selection keeps the selection, so the menu acts on all of it.
        if (layer != null && !vm.SelectedLayers.Contains(layer))
            vm.SelectedLayer = layer;

        e.Handled = ShowLayerMenu(vm, (Control)sender, onLayer: layer != null);
    }

    /// <summary>
    /// The context menu of the selected layer, shared by the layer list and the preview: copy, cut or
    /// paste it, take it as the default for new layers, move it up or down, delete it. Off a layer
    /// (<paramref name="onLayer"/> false) it only offers to paste, and opens nothing when there is
    /// nothing to paste.
    /// </summary>
    private static bool ShowLayerMenu(TouchButtonSettingsViewModel vm, Control target, bool onLayer = true)
    {
        if (!vm.CanEditCanvas) return false;

        MenuFlyout menu = new();

        if (!onLayer)
        {
            if (!vm.CanPasteLayer) return false;
            menu.Items.Add(new MenuItem { Header = Loc.Tr("ButtonMenu_Paste"), Command = vm.PasteLayerCommand });
            menu.ShowAt(target, showAtPointer: true);
            return true;
        }

        if (!vm.HasSelectedLayer) return false;

        menu.Items.Add(new MenuItem
        {
            Header = Loc.Tr("ButtonMenu_Copy"),
            Command = vm.CopyLayerCommand,
            IsEnabled = vm.CanCopySelectedLayer
        });
        menu.Items.Add(new MenuItem
        {
            Header = Loc.Tr("ButtonMenu_Cut"),
            Command = vm.CutLayerCommand,
            IsEnabled = vm.CanCopySelectedLayer && vm.CanDeleteSelectedLayer
        });
        menu.Items.Add(new MenuItem
        {
            Header = Loc.Tr("ButtonMenu_Paste"),
            Command = vm.PasteLayerCommand,
            IsEnabled = vm.CanPasteLayer
        });
        menu.Items.Add(new Separator());

        if (vm.CanUseLayerAsDefault)
        {
            MenuItem useAsDefault = new()
            {
                Header = Loc.Tr("TouchButton_UseAsLayerDefault"),
                Command = vm.UseLayerAsDefaultCommand
            };
            ToolTip.SetTip(useAsDefault, Loc.Tr("TouchButton_UseAsLayerDefaultHint"));
            menu.Items.Add(useAsDefault);
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(new MenuItem { Header = Loc.Tr("TouchButton_MoveLayerUp"), Command = vm.MoveLayerUpCommand });
        menu.Items.Add(new MenuItem { Header = Loc.Tr("TouchButton_MoveLayerDown"), Command = vm.MoveLayerDownCommand });
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem
        {
            Header = Loc.Tr("TouchButton_DeleteLayer"),
            Command = vm.RemoveLayerCommand,
            IsEnabled = vm.CanDeleteSelectedLayer
        });

        menu.ShowAt(target, showAtPointer: true);
        return true;
    }

    // The properties panel builds the text layer's template on the next layout pass, so the box is
    // looked up once that pass ran. A command-owned or dynamic layer's box takes no typing.
    private void OnTextEditRequested(object sender, EventArgs e)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            TextBox box = this.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(t => t.Name == "LayerTextBox");
            if (box == null || box.IsReadOnly || !box.IsEffectivelyEnabled) return;

            box.Focus();
            box.SelectAll();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void LayerTextBox_GotFocus(object sender, FocusChangedEventArgs e) =>
        (DataContext as TouchButtonSettingsViewModel)?.BeginTextTyping();

    private void LayerTextBox_LostFocus(object sender, FocusChangedEventArgs e) =>
        (DataContext as TouchButtonSettingsViewModel)?.EndTextTyping();

    private void Editor_PointerPressed(object sender, PointerPressedEventArgs e)
    {
        if (DataContext is not TouchButtonSettingsViewModel vm || vm.ButtonData == null) return;

        var pos = e.GetPosition(EditorRoot);

        // Right-click selects the layer under the pointer and opens its menu instead of dragging it.
        if (e.GetCurrentPoint(EditorRoot).Properties.IsRightButtonPressed)
        {
            LayerBase hit = vm.SelectedLayer != null &&
                            IsInside(pos, vm.SelectionLeft, vm.SelectionTop, vm.SelectionWidth, vm.SelectionHeight)
                ? vm.SelectedLayer
                : HitTestLayer(vm, pos);
            if (hit != null && !vm.SelectedLayers.Contains(hit))
                vm.SelectedLayer = hit;

            e.Handled = ShowLayerMenu(vm, EditorRoot, onLayer: hit != null);
            return;
        }

        // 1) Handle hit-test — only meaningful for layers that show handles
        //    (suppressed for text layers via ScaleHandlesVisible).
        if (vm.ScaleHandlesVisible && e.Source is Rectangle r && r.Tag is string tag &&
            TryParseHandleSign(tag, out var sx, out var sy))
        {
            BeginHandleDrag(vm, vm.SelectedLayer, sx, sy, pos);
            e.Handled = true;
            return;
        }

        // 2) Selection-rect hit (Move) or layer body hit (Select + Move)
        var picked = vm.SelectedLayer != null &&
                     IsInside(pos, vm.SelectionLeft, vm.SelectionTop, vm.SelectionWidth, vm.SelectionHeight)
            ? vm.SelectedLayer
            : HitTestLayer(vm, pos);

        // Ctrl+click adds the layer to the selection or takes it out (issue #679).
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            LayerBase toggled = HitTestLayer(vm, pos);
            if (toggled != null)
            {
                vm.ToggleLayerSelection(toggled);
                PreviewScroll.Focus(NavigationMethod.Pointer);
            }

            e.Handled = true;
            return;
        }

        if (picked != null)
        {
            // A layer of a multiple selection keeps the selection, so the drag moves all of it;
            // a click on it without dragging selects it alone on release.
            _collapseOnRelease = null;
            if (vm.HasMultipleSelectedLayers && vm.SelectedLayers.Contains(picked))
            {
                if (!ReferenceEquals(picked, vm.SelectedLayer))
                    vm.SelectLayers(vm.SelectedLayers, picked);
                _collapseOnRelease = picked;
            }
            else if (!ReferenceEquals(picked, vm.SelectedLayer))
                vm.SelectedLayer = picked;

            // Take the focus off any slider or field, so arrow keys nudge the layer next.
            PreviewScroll.Focus(NavigationMethod.Pointer);

            // A double-click on a text layer starts typing instead of dragging it.
            if (e.ClickCount == 2 && picked is TextLayer)
            {
                vm.RequestTextEdit();
                e.Handled = true;
                return;
            }

            BeginMoveDrag(vm, picked, pos);
            e.Handled = true;
            return;
        }

        // 3) Nothing hit → deselect; on a split wheel, edit the segment that was clicked
        vm.SelectedLayer = null;
        vm.TrySelectWheelSegmentAt(pos.X, pos.Y);
    }

    private void Editor_PointerMoved(object sender, PointerEventArgs e)
    {
        if (_dragMode == DragMode.None)
        {
            // Not dragging: on a split wheel, show which segment a click would select.
            if (DataContext is TouchButtonSettingsViewModel hoverVm)
            {
                var hover = e.GetPosition(EditorRoot);
                hoverVm.UpdateWheelHover(hover.X, hover.Y);
            }

            return;
        }
        if (DataContext is not TouchButtonSettingsViewModel vm || vm.SelectedLayer == null) return;

        var pos = e.GetPosition(EditorRoot);
        var canvasToDevice = 1.0 / vm.EditorToDeviceScale;

        switch (_dragMode)
        {
            case DragMode.Move:
                {
                    var dxDev = (int)Math.Round((pos.X - _dragStartCanvas.X) * canvasToDevice);
                    var dyDev = (int)Math.Round((pos.Y - _dragStartCanvas.Y) * canvasToDevice);
                    var newPosX = _startPosX + dxDev;
                    var newPosY = _startPosY + dyDev;

                    if (vm.SnapToGrid && _moveHasBase)
                    {
                        const int step = TouchButtonSettingsViewModel.GridStepDevice;
                        var snappedLeft = Math.Round((_moveBaseLeftDev + newPosX) / step) * step;
                        var snappedTop = Math.Round((_moveBaseTopDev + newPosY) / step) * step;
                        newPosX = (int)Math.Round(snappedLeft - _moveBaseLeftDev);
                        newPosY = (int)Math.Round(snappedTop - _moveBaseTopDev);
                    }

                    int deltaX = newPosX - _startPosX;
                    int deltaY = newPosY - _startPosY;
                    if (deltaX != 0 || deltaY != 0)
                        _collapseOnRelease = null;

                    foreach ((LayerBase moved, int startX, int startY) in _moveStarts)
                    {
                        moved.PositionX = startX + deltaX;
                        moved.PositionY = startY + deltaY;
                    }
                    break;
                }
            case DragMode.Handle:
                {
                    var altHeld = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
                    var shiftHeld = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

                    // In device-pixel space:
                    var dxDev = (pos.X - _dragStartCanvas.X) * canvasToDevice;
                    var dyDev = (pos.Y - _dragStartCanvas.Y) * canvasToDevice;

                    // Snap the dragged edge/corner to the grid. The active edge moves by
                    // exactly dxDev/dyDev from its start position (true for both resize and
                    // crop), so snapping the edge reduces to snapping the delta.
                    if (vm.SnapToGrid)
                    {
                        const int step = TouchButtonSettingsViewModel.GridStepDevice;
                        if (_handleSignX != 0)
                        {
                            var startEdgeX = _startDrawX + (_handleSignX > 0 ? _startDstW : 0);
                            dxDev = (Math.Round((startEdgeX + dxDev) / step) * step) - startEdgeX;
                        }
                        if (_handleSignY != 0)
                        {
                            var startEdgeY = _startDrawY + (_handleSignY > 0 ? _startDstH : 0);
                            dyDev = (Math.Round((startEdgeY + dyDev) / step) * step) - startEdgeY;
                        }
                    }

                    if (altHeld && _isImageLayer && vm.SelectedLayer is ImageLayer img)
                        ApplyCrop(img, dxDev, dyDev);
                    else
                        ApplyResize(vm.SelectedLayer, dxDev, dyDev, shiftHeld);
                    break;
                }
        }

        vm.PreviewRefreshDuringDrag();
        e.Handled = true;
    }

    private void Editor_PointerReleased(object sender, PointerReleasedEventArgs e)
    {
        if (_dragMode == DragMode.None) return;
        _dragMode = DragMode.None;

        if (DataContext is TouchButtonSettingsViewModel vm && vm.ButtonData != null)
        {
            vm.ButtonData.IgnoreRefresh = false;
            vm.ButtonData.Refresh();

            if (_collapseOnRelease != null)
                vm.SelectedLayer = _collapseOnRelease;
        }

        _collapseOnRelease = null;
        _moveStarts.Clear();

        e.Handled = true;
    }

    private void BeginMoveDrag(TouchButtonSettingsViewModel vm, LayerBase layer, Point pos)
    {
        _dragMode = DragMode.Move;
        _dragStartCanvas = pos;
        _startPosX = layer.PositionX;
        _startPosY = layer.PositionY;

        // Every selected layer moves by the dragged layer's offset; the snap follows the dragged one.
        _moveStarts.Clear();
        foreach (LayerBase moved in MovableSelection(vm).Append(layer).Distinct())
            _moveStarts.Add((moved, moved.PositionX, moved.PositionY));

        _moveHasBase = TryGetMoveBase(vm, layer, out _moveBaseLeftDev, out _moveBaseTopDev);

        vm.ButtonData.IgnoreRefresh = true;
    }

    /// <summary>
    /// The layer rect's device-space origin minus its current position offset, so snap-to-grid
    /// can compute the rect's edge from any candidate position offset.
    /// </summary>
    private static bool TryGetMoveBase(TouchButtonSettingsViewModel vm, LayerBase layer,
                                       out double baseLeft, out double baseTop)
    {
        var bounds = BitmapHelper.GetLayerEditorBounds(
            layer,
            vm.EditorCanvasWidth,
            vm.EditorCanvasHeight,
            vm.DeviceWidth,
            vm.DeviceHeight,
            vm.FitWidth);
        if (bounds is not { } b)
        {
            baseLeft = baseTop = 0;
            return false;
        }

        var scale = vm.EditorToDeviceScale;
        baseLeft = ((b.Left - vm.FrameOffsetX) / scale) - layer.PositionX;
        baseTop = ((b.Top - vm.FrameOffsetY) / scale) - layer.PositionY;
        return true;
    }

    private void BeginHandleDrag(TouchButtonSettingsViewModel vm, LayerBase layer,
        int signX, int signY, Point pos)
    {
        _dragMode = DragMode.Handle;
        _dragStartCanvas = pos;
        _handleSignX = signX;
        _handleSignY = signY;
        _isImageLayer = layer is ImageLayer;

        _startPosX = layer.PositionX;
        _startPosY = layer.PositionY;
        _startScaleX = layer.EffectiveScaleX;
        _startScaleY = layer.EffectiveScaleY;

        // Beside a dial label a layer too wide for the free part is drawn shrunk (issue #708). The
        // resize starts from the drawn size, so the first pixels of the drag already change it.
        double shrink = BitmapHelper.LayerShrinkToSurface(layer, vm.DeviceWidth, vm.DeviceHeight, vm.FitWidth);
        _startScaleX *= shrink;
        _startScaleY *= shrink;

        // Compute the layer's current display rect in device-pixel space.
        // For image layers we also resolve the effective source rect so the
        // crop math operates on absolute source pixel coordinates.
        var deviceWidth = vm.DeviceWidth;
        var deviceHeight = vm.DeviceHeight;
        if (layer is ImageLayer img && img.CachedImage != null)
        {
            // Crop math works in source pixels, which a downscaled animation frame is not in.
            SkiaSharp.SKSizeI source = BitmapHelper.SourceSizeOf(img.CachedImage);
            _bmpWidth = source.Width;
            _bmpHeight = source.Height;

            if (!img.SourceRect.IsEmpty && img.SourceRect.Width > 0 && img.SourceRect.Height > 0)
            {
                _startSrcLeft = img.SourceRect.Left;
                _startSrcTop = img.SourceRect.Top;
                _startSrcRight = img.SourceRect.Right;
                _startSrcBottom = img.SourceRect.Bottom;
            }
            else
            {
                _startSrcLeft = 0;
                _startSrcTop = 0;
                _startSrcRight = _bmpWidth;
                _startSrcBottom = _bmpHeight;
            }

            var srcW = _startSrcRight - _startSrcLeft;
            var srcH = _startSrcBottom - _startSrcTop;
            var fit = Math.Min(vm.FitWidth / srcW, deviceHeight / srcH);
            _startDstW = srcW * fit * _startScaleX;
            _startDstH = srcH * fit * _startScaleY;
            _startDrawX = ((deviceWidth - _startDstW) / 2.0) + _startPosX;
            _startDrawY = ((deviceHeight - _startDstH) / 2.0) + _startPosY;
        }
        else if (layer is TextLayer text)
        {
            _startBoxW = text.EffectiveBoxWidth;
            _startBoxH = text.EffectiveBoxHeight;
            _startDstW = _startBoxW;
            _startDstH = _startBoxH;
            if (text.Centered)
            {
                _startDrawX = ((deviceWidth - _startBoxW) / 2.0) + text.PositionX;
                _startDrawY = ((deviceHeight - _startBoxH) / 2.0) + text.PositionY;
            }
            else
            {
                _startDrawX = text.PositionX;
                _startDrawY = text.PositionY;
            }
        }
        else
        {
            // Symbol or other future layer: use the selection bounds.
            var canvasToDevice = 1.0 / vm.EditorToDeviceScale;
            _startDstW = vm.SelectionWidth * canvasToDevice;
            _startDstH = vm.SelectionHeight * canvasToDevice;
            _startDrawX = (vm.SelectionLeft - vm.FrameOffsetX) * canvasToDevice;
            _startDrawY = (vm.SelectionTop - vm.FrameOffsetY) * canvasToDevice;
        }

        vm.ButtonData.IgnoreRefresh = true;
    }

    /// <summary>
    /// OBS-style resize:
    /// <list type="bullet">
    /// <item>Edge handles (N/S/E/W) always change only their own axis — the
    /// orthogonal axis is never touched, so aspect can change naturally.</item>
    /// <item>Corner handles preserve aspect by default: the drag delta is
    /// projected onto the line through the pivot in the original handle
    /// direction, so the corner travels along the box's diagonal regardless
    /// of which way the mouse moves.</item>
    /// <item>Holding Shift on a corner unlocks the aspect ratio so X and Y
    /// follow the pointer independently.</item>
    /// </list>
    /// The pivot is the opposite corner/edge midpoint and stays pinned in
    /// device-pixel space.
    /// </summary>
    private void ApplyResize(LayerBase layer, double dxDev, double dyDev, bool shiftHeld)
    {
        if (_startDstW <= 0 || _startDstH <= 0) return;

        double factorX, factorY;

        if (_handleSignX != 0 && _handleSignY != 0 && !shiftHeld)
        {
            // Corner + aspect lock: project pointer drag onto the original
            // handle vector. Same factor on both axes ⇒ aspect preserved.
            var hvx = _handleSignX * _startDstW;
            var hvy = _handleSignY * _startDstH;
            var l2 = (hvx * hvx) + (hvy * hvy);
            if (l2 <= 0) return;
            var l = Math.Sqrt(l2);
            var proj = l + (((dxDev * hvx) + (dyDev * hvy)) / l);
            var factor = proj / l;
            factorX = factor;
            factorY = factor;
        }
        else
        {
            // Edge handle, or shift-held corner: per-axis, independent.
            factorX = _handleSignX == 0 ? 1.0 : (_startDstW + (_handleSignX * dxDev)) / _startDstW;
            factorY = _handleSignY == 0 ? 1.0 : (_startDstH + (_handleSignY * dyDev)) / _startDstH;
        }

        factorX = Math.Max(0.05, factorX);
        factorY = Math.Max(0.05, factorY);

        double finalDstW, finalDstH;
        if (layer is TextLayer text)
        {
            // Text layers don't scale the glyphs — they resize their layout box
            // and re-wrap inside. The handles drive BoxWidth/Height directly.
            var newBoxW = Math.Max(1, (int)Math.Round(_startBoxW * factorX));
            var newBoxH = Math.Max(1, (int)Math.Round(_startBoxH * factorY));
            text.BoxWidth = newBoxW;
            text.BoxHeight = newBoxH;
            finalDstW = newBoxW;
            finalDstH = newBoxH;
        }
        else
        {
            var newScaleX = Math.Clamp(_startScaleX * factorX, 0.05, 20.0);
            var newScaleY = Math.Clamp(_startScaleY * factorY, 0.05, 20.0);
            layer.Scale = newScaleX;
            layer.ScaleY = newScaleY;
            finalDstW = (newScaleX / Math.Max(1e-6, _startScaleX)) * _startDstW;
            finalDstH = (newScaleY / Math.Max(1e-6, _startScaleY)) * _startDstH;
        }

        // Reposition so the pivot (side opposite to the handle) stays put.
        UpdatePositionForResize(layer, finalDstW, finalDstH);
    }

    /// <summary>
    /// Alt-drag handles: change the image layer's <see cref="ImageLayer.SourceRect"/>
    /// such that the dragged side of the display rect tracks the pointer while
    /// the opposite side stays pinned. Scale and position are recomputed so the
    /// renderer outputs exactly that display rect.
    /// </summary>
    private void ApplyCrop(ImageLayer img, double dxDev, double dyDev)
    {
        if (_startDstW <= 0 || _startDstH <= 0) return;
        if (_bmpWidth <= 0 || _bmpHeight <= 0) return;

        var startSrcW = _startSrcRight - _startSrcLeft;
        var startSrcH = _startSrcBottom - _startSrcTop;
        if (startSrcW <= 0 || startSrcH <= 0) return;

        // 1) New display rect size for this drag.
        var newDstW = _startDstW + (_handleSignX * dxDev);
        var newDstH = _startDstH + (_handleSignY * dyDev);
        if (_handleSignX == 0) newDstW = _startDstW;
        if (_handleSignY == 0) newDstH = _startDstH;

        // Minimum 2 device pixels so the result stays grabable.
        newDstW = Math.Max(2.0, newDstW);
        newDstH = Math.Max(2.0, newDstH);
        // Don't allow the crop to "grow" the image past the original frame.
        newDstW = Math.Min(_startDstW, newDstW);
        newDstH = Math.Min(_startDstH, newDstH);

        // 2) New source rect proportional to the displayed shrink.
        var newSrcW = startSrcW * (newDstW / _startDstW);
        var newSrcH = startSrcH * (newDstH / _startDstH);
        var cropX = startSrcW - newSrcW;
        var cropY = startSrcH - newSrcH;

        float newSrcLeft = _startSrcLeft, newSrcRight = _startSrcRight;
        float newSrcTop = _startSrcTop, newSrcBottom = _startSrcBottom;

        if (_handleSignX > 0) newSrcRight = _startSrcRight - (float)cropX;
        else if (_handleSignX < 0) newSrcLeft = _startSrcLeft + (float)cropX;

        if (_handleSignY > 0) newSrcBottom = _startSrcBottom - (float)cropY;
        else if (_handleSignY < 0) newSrcTop = _startSrcTop + (float)cropY;

        newSrcLeft = Math.Clamp(newSrcLeft, 0, _bmpWidth);
        newSrcRight = Math.Clamp(newSrcRight, 0, _bmpWidth);
        newSrcTop = Math.Clamp(newSrcTop, 0, _bmpHeight);
        newSrcBottom = Math.Clamp(newSrcBottom, 0, _bmpHeight);

        if (newSrcRight - newSrcLeft < 1 || newSrcBottom - newSrcTop < 1) return;

        // 3) Recompute scale + position so the renderer reproduces the desired
        //    display rect after re-fitting the cropped source.
        var (_, deviceHeight) = CanvasDeviceSize();
        int fitWidth = DataContext is TouchButtonSettingsViewModel vm ? vm.FitWidth : 90;
        var actualSrcW = newSrcRight - newSrcLeft;
        var actualSrcH = newSrcBottom - newSrcTop;
        var newFit = Math.Min(fitWidth / actualSrcW, deviceHeight / actualSrcH);

        var newScaleX = newDstW / (actualSrcW * newFit);
        var newScaleY = newDstH / (actualSrcH * newFit);

        img.SourceRect = new SerializableRect(newSrcLeft, newSrcTop, newSrcRight, newSrcBottom);
        img.Scale = newScaleX;
        img.ScaleY = newScaleY;

        UpdatePositionForResize(img, newDstW, newDstH);
    }

    /// <summary>
    /// Recomputes <see cref="LayerBase.PositionX"/>/Y so the layer's display rect
    /// keeps the pivot edge/corner (the side opposite to the dragged handle)
    /// anchored at its drag-start device-pixel coordinates.
    /// </summary>
    private void UpdatePositionForResize(LayerBase layer, double newDstW, double newDstH)
    {
        var (deviceWidth, deviceHeight) = CanvasDeviceSize();

        // Pivot side fractions inside the rect: 0 = left/top, 1 = right/bottom, 0.5 = centered.
        double pivotFracX = _handleSignX switch { +1 => 0.0, -1 => 1.0, _ => 0.5 };
        double pivotFracY = _handleSignY switch { +1 => 0.0, -1 => 1.0, _ => 0.5 };

        var pivotXDev = _startDrawX + (pivotFracX * _startDstW);
        var pivotYDev = _startDrawY + (pivotFracY * _startDstH);

        var newDrawX = pivotXDev - (pivotFracX * newDstW);
        var newDrawY = pivotYDev - (pivotFracY * newDstH);

        // Non-centered text stores PositionX/Y as the absolute box top-left.
        // Everything else (images, symbols, centered text) stores them as the
        // offset from the device-center of the bounding rect.
        if (layer is TextLayer { Centered: false })
        {
            layer.PositionX = (int)Math.Round(newDrawX);
            layer.PositionY = (int)Math.Round(newDrawY);
        }
        else
        {
            layer.PositionX = (int)Math.Round(newDrawX - ((deviceWidth - newDstW) / 2.0));
            layer.PositionY = (int)Math.Round(newDrawY - ((deviceHeight - newDstH) / 2.0));
        }
    }

    /// <summary>Device-pixel dimensions of the edited surface (90×90 by default,
    /// 60×270 for a side-strip canvas), read from the bound view model.</summary>
    private (int Width, int Height) CanvasDeviceSize() =>
        DataContext is TouchButtonSettingsViewModel vm ? (vm.DeviceWidth, vm.DeviceHeight) : (90, 90);

    private static bool TryParseHandleSign(string tag, out int signX, out int signY)
    {
        switch (tag)
        {
            case "NW": signX = -1; signY = -1; return true;
            case "N": signX = 0; signY = -1; return true;
            case "NE": signX = 1; signY = -1; return true;
            case "W": signX = -1; signY = 0; return true;
            case "E": signX = 1; signY = 0; return true;
            case "SW": signX = -1; signY = 1; return true;
            case "S": signX = 0; signY = 1; return true;
            case "SE": signX = 1; signY = 1; return true;
            default: signX = 0; signY = 0; return false;
        }
    }

    /// <summary>
    /// Topmost-first hit test against the on-canvas bounds of every layer.
    /// Returns null if the pointer is over empty canvas.
    /// </summary>
    private static LayerBase HitTestLayer(TouchButtonSettingsViewModel vm, Point pos)
    {
        if (vm.ButtonData?.Layers == null) return null;

        for (var i = vm.ButtonData.Layers.Count - 1; i >= 0; i--)
        {
            var layer = vm.ButtonData.Layers[i];
            if (layer == null || !layer.Visible) continue;

            var rect = BitmapHelper.GetLayerEditorBounds(
                layer,
                vm.EditorCanvasWidth,
                vm.EditorCanvasHeight,
                vm.DeviceWidth,
                vm.DeviceHeight,
                vm.FitWidth);

            if (rect == null) continue;

            if (IsInside(pos, rect.Value.Left, rect.Value.Top, rect.Value.Width, rect.Value.Height))
                return layer;
        }

        return null;
    }

    private static bool IsInside(Point p, double x, double y, double w, double h)
        => p.X >= x && p.X <= x + w && p.Y >= y && p.Y <= y + h;
}