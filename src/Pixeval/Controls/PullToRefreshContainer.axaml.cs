// Copyright (c) Pixeval.
// Licensed under the GPL-3.0 License.

using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Metadata;
using Avalonia.VisualTree;
using Pixeval.I18N;
using Pixeval.Utilities;
using SmoothScroll.Avalonia.Controls;

namespace Pixeval.Controls;

/// <summary>
/// Touch-first pull-to-refresh container with rubber-band damping and tactile feedback.
/// </summary>
public partial class PullToRefreshContainer : UserControl
{
    private const double TriggerThreshold = 64;
    private const double MaxPullDistance = 112;

    public static readonly StyledProperty<object?> InnerContentProperty =
        AvaloniaProperty.Register<PullToRefreshContainer, object?>(nameof(InnerContent));

    public static readonly StyledProperty<bool> IsPullEnabledProperty =
        AvaloniaProperty.Register<PullToRefreshContainer, bool>(nameof(IsPullEnabled), defaultValue: true);

    public static readonly DirectProperty<PullToRefreshContainer, bool> IsRefreshingProperty =
        AvaloniaProperty.RegisterDirect<PullToRefreshContainer, bool>(
            nameof(IsRefreshing),
            static c => c.IsRefreshing);

    private readonly TranslateTransform _contentTranslate = new();
    private readonly TranslateTransform _indicatorTranslate = new() { Y = -16 };
    private readonly RotateTransform _pullIconRotate = new();

    private int? _trackedPointerId;
    private Point _startPoint;
    private bool _isPullLocked;
    private bool _isGestureRejected;
    private bool _hasCrossedThreshold;

    [Content]
    public object? InnerContent
    {
        get => GetValue(InnerContentProperty);
        set => SetValue(InnerContentProperty, value);
    }

    public bool IsPullEnabled
    {
        get => GetValue(IsPullEnabledProperty);
        set => SetValue(IsPullEnabledProperty, value);
    }

    public bool IsRefreshing
    {
        get;
        private set => SetAndRaise(IsRefreshingProperty, ref field, value);
    }

    public event EventHandler<RoutedEventArgs>? RefreshRequested;

    public PullToRefreshContainer()
    {
        InitializeComponent();

        ContentHost.RenderTransform = _contentTranslate;
        IndicatorBorder.RenderTransform = _indicatorTranslate;
        PullIcon.RenderTransform = _pullIconRotate;

        AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, OnPointerCaptureLost, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsPullEnabled
            || IsRefreshing
            || e.Pointer.Type is not PointerType.Touch
            || _trackedPointerId is not null)
            return;

        if (!IsDescendantScrollAtTop())
            return;

        _trackedPointerId = e.Pointer.Id;
        _startPoint = e.GetPosition(this);
        _isPullLocked = false;
        _isGestureRejected = false;
        _hasCrossedThreshold = false;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_trackedPointerId != e.Pointer.Id || _isGestureRejected)
            return;

        var pos = e.GetPosition(this);
        var dx = pos.X - _startPoint.X;
        var dy = pos.Y - _startPoint.Y;

        if (!_isPullLocked)
        {
            if (dy < -6 || Math.Abs(dx) > 16)
            {
                _isGestureRejected = true;
                ResetState();
                return;
            }

            if (dy > 10 && dy > Math.Abs(dx) * 1.5 && IsDescendantScrollAtTop())
            {
                _isPullLocked = true;
            }
            else
            {
                return;
            }
        }

        if (dy <= 0)
        {
            ApplyPullVisuals(0);
            return;
        }

        var dampedOffset = MaxPullDistance * (1.0 - Math.Exp(-dy / 140.0));
        ApplyPullVisuals(dampedOffset);
        e.Handled = true;
    }

    private async void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_trackedPointerId != e.Pointer.Id)
            return;

        var shouldRefresh = _isPullLocked && _hasCrossedThreshold;
        _trackedPointerId = null;
        _isPullLocked = false;
        _isGestureRejected = false;

        if (!shouldRefresh)
        {
            ResetVisuals();
            return;
        }

        await TriggerRefreshAsync();
    }

    private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_trackedPointerId == e.Pointer.Id && !IsRefreshing)
            ResetState();
    }

    private async Task TriggerRefreshAsync()
    {
        IsRefreshing = true;
        PullIcon.IsVisible = false;
        RefreshingRing.IsVisible = true;
        StatusTextBlock.Text = I18NManager.GetResource(MainPageResources.MobileNav.Refreshing);
        _contentTranslate.Y = 52;
        _indicatorTranslate.Y = 0;
        IndicatorBorder.Opacity = 1;

        try
        {
            RefreshRequested?.Invoke(this, new RoutedEventArgs());
            await Task.Delay(650);
        }
        finally
        {
            IsRefreshing = false;
            ResetVisuals();
        }
    }

    private void ApplyPullVisuals(double offset)
    {
        _contentTranslate.Y = offset;
        var progress = Math.Clamp(offset / TriggerThreshold, 0, 1);
        IndicatorBorder.Opacity = progress;
        _indicatorTranslate.Y = -16 + (16 * progress);

        var reached = offset >= TriggerThreshold;
        if (reached && !_hasCrossedThreshold)
        {
            _hasCrossedThreshold = true;
            PlatformHapticsHelper.LightImpact?.Invoke();
            _pullIconRotate.Angle = 180;
            StatusTextBlock.Text = I18NManager.GetResource(MainPageResources.MobileNav.ReleaseToRefresh);
        }
        else if (!reached && _hasCrossedThreshold)
        {
            _hasCrossedThreshold = false;
            _pullIconRotate.Angle = 0;
            StatusTextBlock.Text = I18NManager.GetResource(MainPageResources.MobileNav.PullToRefresh);
        }
    }

    private void ResetState()
    {
        _trackedPointerId = null;
        _isPullLocked = false;
        _isGestureRejected = false;
        _hasCrossedThreshold = false;
        ResetVisuals();
    }

    private void ResetVisuals()
    {
        _contentTranslate.Y = 0;
        IndicatorBorder.Opacity = 0;
        _indicatorTranslate.Y = -16;
        _pullIconRotate.Angle = 0;
        PullIcon.IsVisible = true;
        RefreshingRing.IsVisible = false;
        StatusTextBlock.Text = I18NManager.GetResource(MainPageResources.MobileNav.PullToRefresh);
    }

    private bool IsDescendantScrollAtTop()
    {
        foreach (var visual in this.GetVisualDescendants())
        {
            switch (visual)
            {
                case ScrollView scrollView when scrollView.IsEffectivelyVisible:
                    return scrollView.Offset.Y <= 1.0;
                case ScrollViewer scrollViewer when scrollViewer.IsEffectivelyVisible:
                    return scrollViewer.Offset.Y <= 1.0;
            }
        }

        return true;
    }
}
