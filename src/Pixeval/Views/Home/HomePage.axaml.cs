// Copyright (c) Pixeval.
// Licensed under the GPL-3.0 License.

using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Pixeval.Models.Home;
using Pixeval.Models.Navigation;
using Pixeval.Utilities;
using Pixeval.ViewModels.Home;
using Pixeval.Views.Search;

namespace Pixeval.Views.Home;

public sealed partial class HomePage : DrawerPage
{
    public const decimal MinimumGridSize = 1;
    public const decimal MaximumGridSize = 12;

    public static readonly DirectProperty<HomePage, bool> IsMobileLayoutProperty =
        AvaloniaProperty.RegisterDirect<HomePage, bool>(
            nameof(IsMobileLayout),
            static p => p.IsMobileLayout);

    private readonly ObservableCollection<HomePageCardLayout> _cards;
    private bool _isRefreshingGrid;
    private bool _isDisposed;
    private bool _isUpdatingGridSizeControls;
    private bool _isUpdatingSelectedCardControls;
    private HomePageCardControl? _activeCardControl;
    private HomePageCardLayout? _selectedCard;

    public bool IsMobileLayout
    {
        get;
        private set => SetAndRaise(IsMobileLayoutProperty, ref field, value);
    }

    public HomePageViewModel ViewModel { get; }

    public HomePage()
    {
        DataContext = ViewModel = new HomePageViewModel();
        InitializeComponent();

        _cards = App.AppViewModel.HomePageCards;
        ViewModel.PropertyChanged += ViewModel_OnPropertyChanged;
        UpdateGridSizeControls();
        UpdateResponsiveMode(Bounds.Width);
        RefreshGrid();
    }

    private int RowCount => ViewModel.RowCount;

    private int ColumnCount => ViewModel.ColumnCount;

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (UpdateResponsiveMode(e.NewSize.Width))
            RefreshGrid();
    }

    private bool UpdateResponsiveMode(double width)
    {
        var mobile = OperatingSystem.IsIOS() || OperatingSystem.IsAndroid() || (width > 0 && width < 720);
        DrawerLayoutBehavior = mobile ? DrawerLayoutBehavior.Overlay : DrawerLayoutBehavior.Split;
        if (mobile == IsMobileLayout)
            return false;

        IsMobileLayout = mobile;
        return true;
    }

    private void MobilePullToRefresh_OnRefreshRequested(object? sender, RoutedEventArgs e) =>
        RefreshGrid();

    private void QuickSearchButton_OnClick(object? sender, RoutedEventArgs e) =>
        TopLevel.GetTopLevel(this)?.ViewContainer?.NavigateTo(new SearchPage());

    private void QuickCategoryButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: string key }
            || !NavigationPageRegistry.TryGetPage(key, out var def))
            return;

        PlatformHapticsHelper.SelectionChanged?.Invoke();
        TopLevel.GetTopLevel(this)?.ViewContainer?.NavigateTo((Page) Activator.CreateInstance(def.PageType)!);
    }

    private void ViewModel_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not HomePageViewModel viewModel)
            return;
        switch (e.PropertyName)
        {
            case nameof(HomePageViewModel.IsEditMode):
                if (!viewModel.IsEditMode)
                {
                    _activeCardControl?.CancelEdit();
                    _activeCardControl = null;
                    SelectCard(null);
                }

                RefreshEditModeVisuals();
                break;
            case nameof(HomePageViewModel.GridRowsValue):
            case nameof(HomePageViewModel.GridColumnsValue):
                if (!_isUpdatingGridSizeControls)
                    ApplyGridSizeFromViewModel();
                break;
            case nameof(HomePageViewModel.SelectedColumnValue):
            case nameof(HomePageViewModel.SelectedRowValue):
            case nameof(HomePageViewModel.SelectedWidthValue):
            case nameof(HomePageViewModel.SelectedHeightValue):
                if (!_isUpdatingSelectedCardControls)
                    ApplySelectedCardLayoutFromViewModel();
                break;
            case nameof(HomePageViewModel.SelectedBackgroundColor):
                if (!_isUpdatingSelectedCardControls)
                    ApplySelectedCardBackgroundFromViewModel();
                break;
        }
    }
}
