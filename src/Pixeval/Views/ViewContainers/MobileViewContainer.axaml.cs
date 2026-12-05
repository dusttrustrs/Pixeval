// Copyright (c) Pixeval.
// Licensed under the GPL-3.0 License.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Pixeval.AppManagement;
using Pixeval.I18N;
using Pixeval.Models.Navigation;
using Pixeval.Utilities;
using Pixeval.Views.Capability;
using Pixeval.Views.Download;
using Pixeval.Views.Home;
using Pixeval.Views.Login;
using Pixeval.Views.Search;
using Pixeval.Views.Viewers;

namespace Pixeval.Views.ViewContainers;

/// <summary>
/// Mobile-first single-view container featuring a floating Liquid Glass dock,
/// slide-in navigation drawer, safe-area awareness, and interactive left-edge swipe-back.
/// </summary>
public partial class MobileViewContainer : ViewContainerBase
{
    private const double SwipeEdgeWidth = 28;
    private const double SwipeLockMinDistance = 12;
    private const double SwipeCommitFraction = 0.30;
    private const double SwipeFlickVelocityThreshold = 650;

    public static readonly DirectProperty<MobileViewContainer, bool> HasCurrentPageProperty =
        AvaloniaProperty.RegisterDirect<MobileViewContainer, bool>(
            nameof(HasCurrentPage),
            static c => c.HasCurrentPage);

    public static readonly DirectProperty<MobileViewContainer, string?> CurrentPageTitleProperty =
        AvaloniaProperty.RegisterDirect<MobileViewContainer, string?>(
            nameof(CurrentPageTitle),
            static c => c.CurrentPageTitle);

    public static readonly DirectProperty<MobileViewContainer, bool> IsTopHeaderVisibleProperty =
        AvaloniaProperty.RegisterDirect<MobileViewContainer, bool>(
            nameof(IsTopHeaderVisible),
            static c => c.IsTopHeaderVisible);

    public static readonly DirectProperty<MobileViewContainer, bool> IsFloatingNavBackVisibleProperty =
        AvaloniaProperty.RegisterDirect<MobileViewContainer, bool>(
            nameof(IsFloatingNavBackVisible),
            static c => c.IsFloatingNavBackVisible);

    public static readonly DirectProperty<MobileViewContainer, bool> IsRootSafeSpacerVisibleProperty =
        AvaloniaProperty.RegisterDirect<MobileViewContainer, bool>(
            nameof(IsRootSafeSpacerVisible),
            static c => c.IsRootSafeSpacerVisible);

    public static readonly DirectProperty<MobileViewContainer, double> RootSafeTopHeightProperty =
        AvaloniaProperty.RegisterDirect<MobileViewContainer, double>(
            nameof(RootSafeTopHeight),
            static c => c.RootSafeTopHeight);

    public static readonly DirectProperty<MobileViewContainer, bool> IsBottomDockVisibleProperty =
        AvaloniaProperty.RegisterDirect<MobileViewContainer, bool>(
            nameof(IsBottomDockVisible),
            static c => c.IsBottomDockVisible);

    public static readonly DirectProperty<MobileViewContainer, bool> IsDrawerOpenProperty =
        AvaloniaProperty.RegisterDirect<MobileViewContainer, bool>(
            nameof(IsDrawerOpen),
            static c => c.IsDrawerOpen,
            static (c, v) => c.IsDrawerOpen = v);

    private readonly List<Page> _navigationStack = [];
    private readonly Dictionary<Type, Page> _cachedRootTabs = [];
    private readonly List<NavigationPage> _observedNavigationPages = [];

    private IInsetsManager? _insetsManager;
    private Type _activeRootTabType = typeof(HomePage);
    private readonly TranslateTransform _activePageTranslate = new();
    private readonly TranslateTransform _underlayTranslate = new();

    private int? _swipePointerId;
    private Point _swipeStartPoint;
    private Point _swipeLastPoint;
    private DateTimeOffset _swipeLastTimestamp;
    private double _swipeVelocityX;
    private bool _isSwipeLocked;
    private bool _isSwipeRejected;

    public ObservableCollection<NavigationPageItem> DrawerNavigationItems { get; } = [];

    public bool HasCurrentPage
    {
        get;
        private set => SetAndRaise(HasCurrentPageProperty, ref field, value);
    }

    public string? CurrentPageTitle
    {
        get;
        private set => SetAndRaise(CurrentPageTitleProperty, ref field, value);
    }

    public bool IsTopHeaderVisible
    {
        get;
        private set => SetAndRaise(IsTopHeaderVisibleProperty, ref field, value);
    }

    public bool IsFloatingNavBackVisible
    {
        get;
        private set => SetAndRaise(IsFloatingNavBackVisibleProperty, ref field, value);
    }

    public bool IsRootSafeSpacerVisible
    {
        get;
        private set => SetAndRaise(IsRootSafeSpacerVisibleProperty, ref field, value);
    }

    public double RootSafeTopHeight
    {
        get;
        private set => SetAndRaise(RootSafeTopHeightProperty, ref field, value);
    }

    public bool IsBottomDockVisible
    {
        get;
        private set => SetAndRaise(IsBottomDockVisibleProperty, ref field, value);
    }

    public bool IsDrawerOpen
    {
        get;
        set => SetAndRaise(IsDrawerOpenProperty, ref field, value);
    }

    public override bool CanGoBack =>
        GetInnerNavigationPage(ActivePage) is { StackDepth: > 1 }
        || _navigationStack.Count > 1;

    private Page? ActivePage => _navigationStack.Count > 0 ? _navigationStack[^1] : null;

    public MobileViewContainer()
    {
        InitializeComponent();
        ActivePageContainer.RenderTransform = _activePageTranslate;
        UnderlayHost.RenderTransform = _underlayTranslate;
        RebuildNavigation();

        AddHandler(
            ViewModelDisposal.ViewModelDisposalEvent,
            OnViewModelDisposal,
            RoutingStrategies.Bubble,
            handledEventsToo: true);

        AddHandler(
            ViewModelDisposal.RequestDisposeEvent,
            OnRequestDispose,
            RoutingStrategies.Bubble,
            handledEventsToo: true);

        AddHandler(PointerPressedEvent, OnSwipePointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnSwipePointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnSwipePointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, OnSwipePointerCaptureLost, RoutingStrategies.Tunnel, handledEventsToo: true);

        DispatcherTimer.RunOnce(() => LoggingInDescriptionTextBlock.IsVisible = true, TimeSpan.FromSeconds(5));
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);

        var topLevel = TopLevel.GetTopLevel(this);
        Manager = new WindowNotificationManager(topLevel)
        {
            MaxItems = 2,
            Position = NotificationPosition.TopCenter
        };
        FlushPendingNotifications();
        RegisterContentDialogHost(topLevel);

        if (topLevel?.InsetsManager is { } insetsManager)
        {
            _insetsManager = insetsManager;
            insetsManager.DisplayEdgeToEdgePreference = true;
            insetsManager.SafeAreaChanged += InsetsManager_OnSafeAreaChanged;
            ApplySafeArea(insetsManager.SafeAreaPadding);
        }
    }

    protected override void OnUnloaded(RoutedEventArgs e)
    {
        if (_insetsManager is not null)
        {
            _insetsManager.SafeAreaChanged -= InsetsManager_OnSafeAreaChanged;
            _insetsManager = null;
        }

        base.OnUnloaded(e);
    }

    public override void NavigateTo(Page page, bool removeCurrentPage = false)
    {
        ArgumentNullException.ThrowIfNull(page);
        IsDrawerOpen = false;

        if (page is LoginPage)
        {
            ResetToSingleRootPage(page, disposeCachedTabs: true);
            return;
        }

        if (removeCurrentPage)
        {
            if (_navigationStack.Count > 0)
            {
                var removed = _navigationStack[^1];
                _navigationStack.RemoveAt(_navigationStack.Count - 1);
                ActivePageHost.Content = null;
                DisposePage(removed);
            }

            if (_navigationStack.Count is 0)
            {
                if (IsPrimaryTabType(page.GetType()))
                {
                    _activeRootTabType = page.GetType();
                    _cachedRootTabs[page.GetType()] = page;
                }

                _navigationStack.Add(page);
                ShowActivePage(page, animateForward: false);
                return;
            }
        }

        if (_navigationStack.Count is 0 && IsPrimaryTabType(page.GetType()))
        {
            _activeRootTabType = page.GetType();
            _cachedRootTabs[page.GetType()] = page;
        }

        _navigationStack.Add(page);
        ShowActivePage(page, animateForward: _navigationStack.Count > 1);
    }

    public override bool TryGoBack()
    {
        if (IsDrawerOpen)
        {
            IsDrawerOpen = false;
            return true;
        }

        if (GetInnerNavigationPage(ActivePage) is { StackDepth: > 1 } innerNavPage)
        {
            _ = innerNavPage.PopAsync();
            UpdateChromeState();
            return true;
        }

        if (_navigationStack.Count <= 1)
            return false;

        var popped = _navigationStack[^1];
        _navigationStack.RemoveAt(_navigationStack.Count - 1);
        var next = _navigationStack[^1];

        ShowActivePage(next, animateForward: false);
        DisposePage(popped);
        return true;
    }

    public override void ReloadNavigation() => RebuildNavigation();

    private void RebuildNavigation()
    {
        var config = NavigationYamlParser.ParseOrDefault(App.AppViewModel.NavigationMenuYamlText);
        DrawerNavigationItems.Clear();

        var seenTypes = new HashSet<Type>();
        AppendFlattenedPages(config.HeaderItems);
        AppendFlattenedPages(config.FooterItems);
        return;

        void AppendFlattenedPages(IReadOnlyList<NavigationMenuItem> items)
        {
            foreach (var item in items)
            {
                switch (item)
                {
                    case NavigationPageItem pageItem:
                        if (seenTypes.Add(pageItem.PageType))
                            DrawerNavigationItems.Add(pageItem);
                        break;
                    case NavigationFolderItem folderItem:
                        AppendFlattenedPages(folderItem.Children);
                        break;
                }
            }
        }
    }

    private void SelectPrimaryTab(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type tabPageType)
    {
        IsDrawerOpen = false;
        _activeRootTabType = tabPageType;

        if (!_cachedRootTabs.TryGetValue(tabPageType, out var rootPage))
        {
            rootPage = (Page) Activator.CreateInstance(tabPageType)!;
            _cachedRootTabs[tabPageType] = rootPage;
        }

        if (_navigationStack.Count is 1 && ReferenceEquals(_navigationStack[0], rootPage))
            return;

        while (_navigationStack.Count > 1)
        {
            var detail = _navigationStack[^1];
            _navigationStack.RemoveAt(_navigationStack.Count - 1);
            DisposePage(detail);
        }

        _navigationStack.Clear();
        _navigationStack.Add(rootPage);
        ShowActivePage(rootPage, animateForward: false);
    }

    private void ResetToSingleRootPage(Page page, bool disposeCachedTabs)
    {
        ActivePageHost.Content = null;
        while (_navigationStack.Count > 0)
        {
            var top = _navigationStack[^1];
            _navigationStack.RemoveAt(_navigationStack.Count - 1);
            if (!_cachedRootTabs.ContainsValue(top) || disposeCachedTabs)
                DisposePage(top);
        }

        if (disposeCachedTabs)
        {
            foreach (var cached in _cachedRootTabs.Values.ToArray())
            {
                if (!ReferenceEquals(cached, page))
                    DisposePage(cached);
            }

            _cachedRootTabs.Clear();
        }

        _navigationStack.Add(page);
        ShowActivePage(page, animateForward: false);
    }

    private void ShowActivePage(Page page, bool animateForward)
    {
        UnsubscribeAllNavigationPages();
        ObserveNavigationPages(page);

        ActivePageHost.Content = page;
        UnderlayHost.Content = null;
        UnderlayHost.IsVisible = false;
        UnderlayDimmer.IsVisible = false;
        _activePageTranslate.X = 0;

        UpdateChromeState();

        if (animateForward && Bounds.Width > 0)
        {
            _activePageTranslate.X = Math.Min(48, Bounds.Width * 0.14);
            _ = AnimateDoubleAsync(
                v => _activePageTranslate.X = v,
                _activePageTranslate.X,
                0,
                TimeSpan.FromMilliseconds(220));
        }
    }

    private void UpdateChromeState()
    {
        var page = ActivePage;
        HasCurrentPage = page is not null;
        CurrentPageTitle = ResolvePageTitle(page);

        var isRootStack = _navigationStack.Count <= 1;
        var isLogin = page is LoginPage;
        var isImageViewer = page is IllustrationViewerPage;
        var innerNav = GetInnerNavigationPage(page);

        IsBottomDockVisible = isRootStack && !isLogin && PixevalSettings.Instance.IsLoggedIn;

        if (!isRootStack && !isLogin && !isImageViewer)
        {
            if (innerNav is not null)
            {
                IsTopHeaderVisible = false;
                IsFloatingNavBackVisible = innerNav.StackDepth <= 1;
            }
            else
            {
                IsTopHeaderVisible = true;
                IsFloatingNavBackVisible = false;
            }
        }
        else
        {
            IsTopHeaderVisible = false;
            IsFloatingNavBackVisible = false;
        }

        IsRootSafeSpacerVisible = !IsTopHeaderVisible && !isImageViewer;
        UpdateDockActiveStates();
    }

    private void UpdateDockActiveStates()
    {
        var active = ActivePage?.GetType() ?? _activeRootTabType;
        var index = _navigationStack.Count > 1
            ? -1
            : active == typeof(HomePage) ? 0
            : active == typeof(SearchPage) ? 1
            : active == typeof(WorkBookmarksPage) ? 2
            : active == typeof(DownloadPage) ? 3
            : -1;

        HomeTabButton.Classes.Set("active", index is 0);
        SearchTabButton.Classes.Set("active", index is 1);
        BookmarksTabButton.Classes.Set("active", index is 2);
        DownloadTabButton.Classes.Set("active", index is 3);
        MoreTabButton.Classes.Set("active", IsDrawerOpen);
    }

    private static string? ResolvePageTitle(Page? page)
    {
        if (page is null)
            return null;

        if (page.Header?.ToString() is { Length: > 0 } header)
            return header;

        return AvaloniaHelper.PageTypeToHeaderMap.TryGetValue(page.GetType(), out var entry)
            ? I18NManager.GetResource(entry.Header)
            : null;
    }

    private static bool IsPrimaryTabType(Type type) =>
        type == typeof(HomePage)
        || type == typeof(SearchPage)
        || type == typeof(WorkBookmarksPage)
        || type == typeof(DownloadPage);

    private static NavigationPage? GetInnerNavigationPage(Page? page) => page switch
    {
        NavigationPage nav => nav,
        TabbedPage { SelectedPage: NavigationPage innerNav } => innerNav,
        _ => null
    };

    private void ObserveNavigationPages(Page page)
    {
        switch (page)
        {
            case NavigationPage nav:
                AttachNav(nav);
                break;
            case TabbedPage tabbed when tabbed.Pages is not null:
                foreach (var child in tabbed.Pages.OfType<NavigationPage>())
                    AttachNav(child);
                break;
        }

        return;

        void AttachNav(NavigationPage nav)
        {
            _observedNavigationPages.Add(nav);
            nav.Pushed += InnerNav_OnChanged;
            nav.Popped += InnerNav_OnChanged;
            nav.PoppedToRoot += InnerNav_OnChanged;
        }
    }

    private void UnsubscribeAllNavigationPages()
    {
        foreach (var nav in _observedNavigationPages)
        {
            nav.Pushed -= InnerNav_OnChanged;
            nav.Popped -= InnerNav_OnChanged;
            nav.PoppedToRoot -= InnerNav_OnChanged;
        }

        _observedNavigationPages.Clear();
    }

    private void InnerNav_OnChanged(object? sender, EventArgs e) => UpdateChromeState();

    private void InsetsManager_OnSafeAreaChanged(object? sender, SafeAreaChangedArgs e) =>
        ApplySafeArea(e.SafeAreaPadding);

    private void ApplySafeArea(Thickness safeArea)
    {
        RootSafeTopHeight = safeArea.Top;
        TopHeaderBorder.Padding = new Thickness(
            Math.Max(12, safeArea.Left + 8),
            safeArea.Top + 8,
            Math.Max(12, safeArea.Right + 8),
            8);
        FloatingNavBackButton.Margin = new Thickness(
            Math.Max(10, safeArea.Left + 10),
            safeArea.Top + 8,
            0,
            0);
        BottomDockBorder.Margin = new Thickness(
            Math.Max(16, safeArea.Left + 12),
            0,
            Math.Max(16, safeArea.Right + 12),
            Math.Max(12, safeArea.Bottom + 4));
        DrawerSheet.Padding = new Thickness(
            16,
            Math.Max(20, safeArea.Top + 12),
            Math.Max(16, safeArea.Right + 12),
            Math.Max(20, safeArea.Bottom + 12));
    }

    private void PrimaryTabButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: string key }
            || !NavigationPageRegistry.TryGetPage(key, out var def))
            return;

        PlatformHapticsHelper.SelectionChanged?.Invoke();
        SelectPrimaryTab(def.PageType);
    }

    private void MoreDrawerButton_OnClick(object? sender, RoutedEventArgs e)
    {
        PlatformHapticsHelper.SelectionChanged?.Invoke();
        IsDrawerOpen = !IsDrawerOpen;
        UpdateDockActiveStates();
    }

    private void CloseDrawerButton_OnClick(object? sender, RoutedEventArgs e)
    {
        IsDrawerOpen = false;
        UpdateDockActiveStates();
    }

    private void DrawerBackdrop_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        IsDrawerOpen = false;
        UpdateDockActiveStates();
        e.Handled = true;
    }

    private void DrawerNavigationItem_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: NavigationPageItem item }
            || !NavigationPageRegistry.TryGetPage(item.PageKey, out var def))
            return;

        PlatformHapticsHelper.SelectionChanged?.Invoke();
        IsDrawerOpen = false;
        UpdateDockActiveStates();

        if (IsPrimaryTabType(def.PageType))
        {
            SelectPrimaryTab(def.PageType);
            return;
        }

        if (ActivePage?.GetType() == def.PageType)
            return;

        NavigateTo((Page) Activator.CreateInstance(def.PageType)!);
    }

    private void BackButton_OnClick(object? sender, RoutedEventArgs e)
    {
        PlatformHapticsHelper.SelectionChanged?.Invoke();
        _ = TryGoBack();
    }

    private void OpenMyPage_OnClick(object? sender, RoutedEventArgs e)
    {
        IsDrawerOpen = false;
        UpdateDockActiveStates();
        this.CreateUserPage(PixevalSettings.MyId);
    }

    private void SwitchAccount_OnClicked(object? sender, RoutedEventArgs e)
    {
        IsDrawerOpen = false;
        UpdateDockActiveStates();
        NavigateTo(new LoginPage());
    }

    #region Left-Edge Horizontal Swipe-Back

    private void OnSwipePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_swipePointerId is not null || IsDrawerOpen || !CanGoBack)
            return;

        var pos = e.GetPosition(this);
        if (pos.X > SwipeEdgeWidth)
            return;

        _swipePointerId = e.Pointer.Id;
        _swipeStartPoint = pos;
        _swipeLastPoint = pos;
        _swipeLastTimestamp = DateTimeOffset.UtcNow;
        _swipeVelocityX = 0;
        _isSwipeLocked = false;
        _isSwipeRejected = false;
    }

    private void OnSwipePointerMoved(object? sender, PointerEventArgs e)
    {
        if (_swipePointerId != e.Pointer.Id || _isSwipeRejected)
            return;

        var pos = e.GetPosition(this);
        var dx = pos.X - _swipeStartPoint.X;
        var dy = pos.Y - _swipeStartPoint.Y;

        if (!_isSwipeLocked)
        {
            if (Math.Abs(dy) > 16 && Math.Abs(dy) >= Math.Abs(dx))
            {
                _isSwipeRejected = true;
                CancelSwipeVisuals();
                return;
            }

            if (dx > SwipeLockMinDistance && dx > Math.Abs(dy) * 1.4)
            {
                _isSwipeLocked = true;
                PrepareSwipeUnderlay();
            }
            else
            {
                return;
            }
        }

        var now = DateTimeOffset.UtcNow;
        var dt = (now - _swipeLastTimestamp).TotalSeconds;
        if (dt > 0.004)
            _swipeVelocityX = (pos.X - _swipeLastPoint.X) / dt;
        _swipeLastPoint = pos;
        _swipeLastTimestamp = now;

        var width = Math.Max(1, Bounds.Width);
        var clampedDx = Math.Clamp(dx, 0, width);
        var progress = clampedDx / width;

        _activePageTranslate.X = clampedDx;
        _underlayTranslate.X = -width * 0.25 * (1 - progress);
        UnderlayDimmer.Opacity = 0.65 * (1 - progress);
        SwipeBackIndicator.Opacity = Math.Min(1, progress * 3.0);
        SwipeBackIndicator.IsVisible = true;
        e.Handled = true;
    }

    private async void OnSwipePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_swipePointerId != e.Pointer.Id)
            return;

        var wasLocked = _isSwipeLocked;
        var dx = Math.Max(0, e.GetPosition(this).X - _swipeStartPoint.X);
        var velocity = _swipeVelocityX;
        _swipePointerId = null;
        _isSwipeLocked = false;
        _isSwipeRejected = false;

        if (!wasLocked)
            return;

        var width = Math.Max(1, Bounds.Width);
        var shouldPop = dx >= width * SwipeCommitFraction || velocity >= SwipeFlickVelocityThreshold;

        SwipeBackIndicator.IsVisible = false;
        SwipeBackIndicator.Opacity = 0;

        if (shouldPop)
        {
            PlatformHapticsHelper.LightImpact?.Invoke();
            await AnimateDoubleAsync(
                v =>
                {
                    var p = Math.Clamp(v / width, 0, 1);
                    _activePageTranslate.X = v;
                    _underlayTranslate.X = -width * 0.25 * (1 - p);
                    UnderlayDimmer.Opacity = 0.65 * (1 - p);
                },
                dx,
                width,
                TimeSpan.FromMilliseconds(180));

            _ = TryGoBack();
            _activePageTranslate.X = 0;
            _underlayTranslate.X = 0;
            UnderlayHost.Content = null;
            UnderlayHost.IsVisible = false;
            UnderlayDimmer.IsVisible = false;
        }
        else
        {
            await AnimateDoubleAsync(
                v =>
                {
                    var p = Math.Clamp(v / width, 0, 1);
                    _activePageTranslate.X = v;
                    _underlayTranslate.X = -width * 0.25 * (1 - p);
                    UnderlayDimmer.Opacity = 0.65 * (1 - p);
                },
                dx,
                0,
                TimeSpan.FromMilliseconds(180));
            CancelSwipeVisuals();
        }
    }

    private void OnSwipePointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_swipePointerId == e.Pointer.Id)
            CancelSwipeVisuals();
    }

    private void PrepareSwipeUnderlay()
    {
        if (GetInnerNavigationPage(ActivePage) is not { StackDepth: > 1 } && _navigationStack.Count > 1)
        {
            UnderlayHost.Content = _navigationStack[^2];
            UnderlayHost.IsVisible = true;
            UnderlayDimmer.IsVisible = true;
        }
    }

    private void CancelSwipeVisuals()
    {
        _swipePointerId = null;
        _isSwipeLocked = false;
        _isSwipeRejected = false;
        _activePageTranslate.X = 0;
        _underlayTranslate.X = 0;
        UnderlayHost.Content = null;
        UnderlayHost.IsVisible = false;
        UnderlayDimmer.IsVisible = false;
        UnderlayDimmer.Opacity = 0;
        SwipeBackIndicator.IsVisible = false;
        SwipeBackIndicator.Opacity = 0;
    }

    private static async Task AnimateDoubleAsync(
        Action<double> setter,
        double from,
        double to,
        TimeSpan duration)
    {
        const int steps = 12;
        var stepMs = Math.Max(8, (int) (duration.TotalMilliseconds / steps));
        var easing = new SplineEasing(0.22, 1, 0.36, 1);
        for (var i = 1; i <= steps; i++)
        {
            var value = from + ((to - from) * easing.Ease((double) i / steps));
            if (Dispatcher.UIThread.CheckAccess())
                setter(value);
            else
                await Dispatcher.UIThread.InvokeAsync(() => setter(value));
            await Task.Delay(stepMs);
        }

        if (Dispatcher.UIThread.CheckAccess())
            setter(to);
        else
            await Dispatcher.UIThread.InvokeAsync(() => setter(to));
    }

    #endregion

    #region Disposal Management

    private void OnViewModelDisposal(object? sender, ViewModelDisposalEventArgs e)
    {
        if (e.Source is not Control source)
            return;

        var parentPage = source is Page sourcePage && _navigationStack.Contains(sourcePage)
            ? sourcePage
            : source.GetLogicalAncestors().OfType<Page>().FirstOrDefault(_navigationStack.Contains)
              ?? source.GetVisualAncestors().OfType<Page>().FirstOrDefault(_navigationStack.Contains);
        if (parentPage is null)
            return;

        ViewModelDisposal.Register(parentPage, e.Disposable);
        e.Handled = true;
    }

    private static void OnRequestDispose(object? sender, RoutedEventArgs e)
    {
        if (e.Source is not Control control)
            return;

        DisposePage(control);
        e.Handled = true;
    }

    private static void DisposePage(Control page)
    {
        var args = new RoutedEventArgs(ViewModelDisposal.RequestDisposeEvent, page);
        page.RaiseEvent(args);
        if (!args.Handled)
            ViewModelDisposal.Dispose(page);
    }

    #endregion
}
