// Copyright (c) Pixeval.
// Licensed under the GPL-3.0 License.

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Pixeval.AppManagement;
using Pixeval.Controls;
using Pixeval.I18N;
using Pixeval.Models.Options;
using Pixeval.Utilities;
using Pixeval.ViewModels.Viewers;

namespace Pixeval.Views.Viewers;

public partial class IllustrationViewerPage : ContentPage
{
    private const double BackEdgeReserve = 28;
    private const double SwipeLockMinDistance = 16;
    private const double SwipeCommitFraction = 0.22;
    private const double SwipeFlickVelocityThreshold = 550;

    private readonly TranslateTransform _viewerDragTranslate = new();
    private int? _touchPointerId;
    private Point _touchStartPoint;
    private Point _lastTouchPoint;
    private DateTimeOffset _lastTouchTime;
    private double _touchVelocityX;
    private bool _swipeLocked;
    private bool _gestureRejected;
    private CancellationTokenSource? _singleTapCts;
    private IInsetsManager? _insetsManager;

    private IllustrationViewerPageViewModel ViewModel => (IllustrationViewerPageViewModel) DataContext!;

    public IllustrationViewerPage() : this(null)
    {
    }

    public IllustrationViewerPage(IllustrationViewerPageViewModel? viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();

        I.RenderTransform = _viewerDragTranslate;

        ViewerCanvasPanel.AddHandler(PointerPressedEvent, OnCanvasPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        ViewerCanvasPanel.AddHandler(PointerMovedEvent, OnCanvasPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        ViewerCanvasPanel.AddHandler(PointerReleasedEvent, OnCanvasPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        ViewerCanvasPanel.AddHandler(PointerCaptureLostEvent, OnCanvasPointerCaptureLost, RoutingStrategies.Tunnel, handledEventsToo: true);
        ViewerCanvasPanel.Tapped += OnCanvasTapped;
        ViewerCanvasPanel.DoubleTapped += OnCanvasDoubleTapped;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        _ = KeyboardShortcut.TryExecute(e, Key.Left, ViewModel.PrevCommand)
            || KeyboardShortcut.TryExecute(e, Key.Right, ViewModel.NextCommand)
            || KeyboardShortcut.TryExecute(e, Key.Up, ViewModel.PrevWorkCommand)
            || KeyboardShortcut.TryExecute(e, Key.Down, ViewModel.NextWorkCommand);
    }

    private void BackButton_OnClick(object? sender, RoutedEventArgs e)
    {
        PlatformHapticsHelper.SelectionChanged?.Invoke();
        _ = TopLevel.GetTopLevel(this)?.ViewContainer?.TryGoBack();
    }

    private async void ShareCurrentImage_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.CurrentImage?.CurrentPage is not { } page)
            return;

        if (!PlatformShareHelper.IsNativeShareSupported)
        {
            if (page.SaveAsCommand.CanExecute(this))
                page.SaveAsCommand.Execute(this);
            return;
        }

        if (page.DisplaySource.Frames is not [var singleFrame, ..])
        {
            TopLevel.GetTopLevel(this)?.ViewContainer?.ShowWarning(
                I18NManager.GetResource(DownloadPageResources.ExportSelectedNoFilesWarning));
            return;
        }

        try
        {
            var id = ViewModel.CurrentIllustration?.Id ?? "artwork";
            var sharePath = Path.Combine(AppInfo.TempFolder, "Share", $"{id}_p{page.Index}.png");
            if (Path.GetDirectoryName(sharePath) is { Length: > 0 } dir)
                _ = Directory.CreateDirectory(dir);

            await Task.Run(() =>
            {
                using var stream = File.Create(sharePath);
                singleFrame.Save(stream, new PngBitmapEncoderOptions());
            });

            _ = await PlatformShareHelper.SharePathAsync(sharePath);
        }
        catch (Exception ex)
        {
            TopLevel.GetTopLevel(this)?.ViewContainer?.ShowError(
                I18NManager.GetResource(DownloadPageResources.ExportSelectedFailed),
                ex.Message);
        }
    }

    private void PrevButton_OnRightClick(object? sender, ContextRequestedEventArgs e) => ViewModel.PrevWorkCommand.Execute(null);

    private void NextButton_OnRightClick(object? sender, ContextRequestedEventArgs e) => ViewModel.NextWorkCommand.Execute(null);

    private void AutoPlayMenuFlyout_OnOpened(object? sender, RoutedEventArgs e)
    {
        SetMenuItem(AutoPlayInterval1SecondMenuItem, ViewModel.AutoPlayInterval);
        SetMenuItem(AutoPlayInterval3SecondsMenuItem, ViewModel.AutoPlayInterval);
        SetMenuItem(AutoPlayInterval5SecondsMenuItem, ViewModel.AutoPlayInterval);
        SetMenuItem(AutoPlayInterval10SecondsMenuItem, ViewModel.AutoPlayInterval);
        SetMenuItem(AutoPlayInterval15SecondsMenuItem, ViewModel.AutoPlayInterval);
        SetMenuItem(AutoPlayInterval30SecondsMenuItem, ViewModel.AutoPlayInterval);

        SetMenuItem(AutoPlaySequentialModeMenuItem, ViewModel.AutoPlayMode);
        SetMenuItem(AutoPlayLoopPlaybackModeMenuItem, ViewModel.AutoPlayMode);
        SetMenuItem(AutoPlayCurrentWorkScopeMenuItem, ViewModel.AutoPlayScope);
        SetMenuItem(AutoPlayAllWorksScopeMenuItem, ViewModel.AutoPlayScope);
        return;

        static void SetMenuItem(MenuItem menuItem, object value) => menuItem.IsChecked = Equals(value, menuItem.Tag);
    }

    private void AutoPlayIntervalMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: int interval })
            ViewModel.AutoPlayInterval = interval;
    }

    private void AutoPlayModeMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: IllustrationViewerAutoPlayMode mode })
            ViewModel.AutoPlayMode = mode;
    }

    private void AutoPlayScopeMenuItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: IllustrationViewerAutoPlayScope scope })
            ViewModel.AutoPlayScope = scope;
    }

    #region Touch Swipe & Overlay Gestures

    private void OnCanvasPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type is not PointerType.Touch || _touchPointerId is not null)
            return;

        var pos = e.GetPosition(ViewerCanvasPanel);
        if (pos.X <= BackEdgeReserve || IsInsideChrome(e.Source as Visual))
            return;

        _touchPointerId = e.Pointer.Id;
        _touchStartPoint = pos;
        _lastTouchPoint = pos;
        _lastTouchTime = DateTimeOffset.UtcNow;
        _touchVelocityX = 0;
        _swipeLocked = false;
        _gestureRejected = false;
    }

    private void OnCanvasPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_touchPointerId != e.Pointer.Id || _gestureRejected)
            return;

        var pos = e.GetPosition(ViewerCanvasPanel);
        var dx = pos.X - _touchStartPoint.X;
        var dy = pos.Y - _touchStartPoint.Y;

        if (!_swipeLocked)
        {
            if (Math.Abs(dy) > 16 && Math.Abs(dy) >= Math.Abs(dx))
            {
                _gestureRejected = true;
                return;
            }

            if (Math.Abs(dx) > SwipeLockMinDistance && Math.Abs(dx) > Math.Abs(dy) * 1.4)
            {
                if (!I.IsSwipeMode || !(I.SwipeImageViewer?.CurrentPage?.IsAtHorizontalEdge(dx) ?? true))
                {
                    _gestureRejected = true;
                    return;
                }

                _swipeLocked = true;
            }
            else
            {
                return;
            }
        }

        var now = DateTimeOffset.UtcNow;
        var dt = (now - _lastTouchTime).TotalSeconds;
        if (dt > 0.004)
            _touchVelocityX = (pos.X - _lastTouchPoint.X) / dt;
        _lastTouchPoint = pos;
        _lastTouchTime = now;

        var canAdvance = dx < 0 ? ViewModel.NextCommand.CanExecute(null) : ViewModel.PrevCommand.CanExecute(null);
        _viewerDragTranslate.X = canAdvance ? dx : dx * 0.35;
        e.Handled = true;
    }

    private async void OnCanvasPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_touchPointerId != e.Pointer.Id)
            return;

        var wasLocked = _swipeLocked;
        var dx = e.GetPosition(ViewerCanvasPanel).X - _touchStartPoint.X;
        var velocity = _touchVelocityX;
        _touchPointerId = null;
        _swipeLocked = false;
        _gestureRejected = false;

        if (!wasLocked)
            return;

        var width = Math.Max(1, ViewerCanvasPanel.Bounds.Width);
        var triggerNext = dx < -(width * SwipeCommitFraction) || velocity < -SwipeFlickVelocityThreshold;
        var triggerPrev = dx > width * SwipeCommitFraction || velocity > SwipeFlickVelocityThreshold;

        if (triggerNext && ViewModel.NextCommand.CanExecute(null))
        {
            PlatformHapticsHelper.SelectionChanged?.Invoke();
            _viewerDragTranslate.X = 0;
            ViewModel.NextCommand.Execute(null);
        }
        else if (triggerPrev && ViewModel.PrevCommand.CanExecute(null))
        {
            PlatformHapticsHelper.SelectionChanged?.Invoke();
            _viewerDragTranslate.X = 0;
            ViewModel.PrevCommand.Execute(null);
        }
        else
        {
            await SnapDragBackAsync(_viewerDragTranslate.X);
        }
    }

    private void OnCanvasPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_touchPointerId == e.Pointer.Id)
        {
            _touchPointerId = null;
            _swipeLocked = false;
            _gestureRejected = false;
            _viewerDragTranslate.X = 0;
        }
    }

    private async void OnCanvasTapped(object? sender, TappedEventArgs e)
    {
        if (IsInsideChrome(e.Source as Visual))
            return;

        _singleTapCts?.Cancel();
        _singleTapCts?.Dispose();
        var cts = new CancellationTokenSource();
        _singleTapCts = cts;

        try
        {
            await Task.Delay(230, cts.Token);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        var next = !FloatingPane.GetTouchVisible(FloatingTopBar);
        FloatingPane.SetTouchVisible(FloatingTopBar, next);
        FloatingPane.SetTouchVisible(FloatingToolbarPane, next);
    }

    private void OnCanvasDoubleTapped(object? sender, TappedEventArgs e)
    {
        _singleTapCts?.Cancel();
        _singleTapCts?.Dispose();
        _singleTapCts = null;
    }

    private bool IsInsideChrome(Visual? visual)
    {
        while (visual is not null)
        {
            if (ReferenceEquals(visual, FloatingTopBar) || ReferenceEquals(visual, FloatingToolbarPane))
                return true;
            visual = visual.GetVisualParent();
        }

        return false;
    }

    private async Task SnapDragBackAsync(double from)
    {
        const int steps = 10;
        var easing = new SplineEasing(0.22, 1, 0.36, 1);
        for (var i = 1; i <= steps; i++)
        {
            _viewerDragTranslate.X = from * (1 - easing.Ease((double) i / steps));
            await Task.Delay(12);
        }

        _viewerDragTranslate.X = 0;
    }

    #endregion

    #region Disposal & SafeArea

    /// <inheritdoc />
    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);

        if (OperatingSystem.IsIOS() || OperatingSystem.IsAndroid())
        {
            FloatingPane.SetTouchVisible(FloatingTopBar, true);
            FloatingPane.SetTouchVisible(FloatingToolbarPane, true);
        }

        if (TopLevel.GetTopLevel(this)?.InsetsManager is { } insetsManager)
        {
            _insetsManager = insetsManager;
            insetsManager.SafeAreaChanged += InsetsManager_OnSafeAreaChanged;
            ApplySafeArea(insetsManager.SafeAreaPadding);
        }

        RaiseEvent(new ViewModelDisposalEventArgs(ViewModelDisposal.ViewModelDisposalEvent, ViewModel));
    }

    protected override void OnUnloaded(RoutedEventArgs e)
    {
        _singleTapCts?.Cancel();
        _singleTapCts?.Dispose();
        _singleTapCts = null;

        if (_insetsManager is not null)
        {
            _insetsManager.SafeAreaChanged -= InsetsManager_OnSafeAreaChanged;
            _insetsManager = null;
        }

        base.OnUnloaded(e);
    }

    private void InsetsManager_OnSafeAreaChanged(object? sender, SafeAreaChangedArgs e) =>
        ApplySafeArea(e.SafeAreaPadding);

    private void ApplySafeArea(Thickness safeArea)
    {
        FloatingTopBar.Margin = new Thickness(
            Math.Max(16, safeArea.Left + 8),
            Math.Max(12, safeArea.Top + 6),
            Math.Max(16, safeArea.Right + 8),
            0);
        FloatingToolbarPane.Margin = new Thickness(
            Math.Max(16, safeArea.Left + 8),
            0,
            Math.Max(16, safeArea.Right + 8),
            Math.Max(16, safeArea.Bottom + 6));
    }

    #endregion
}
