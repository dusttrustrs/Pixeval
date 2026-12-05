// Copyright (c) Pixeval.
// Licensed under the GPL-3.0 License.

using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Selection;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Mako.Model;
using Pixeval.AppManagement;
using Pixeval.I18N;
using Pixeval.Models.Download;
using Pixeval.Models.Options;
using Pixeval.Utilities;
using Pixeval.ViewModels;
using Pixeval.Views.Viewers;

namespace Pixeval.Views.Download;

public partial class DownloadItemView : ContentPage, IDisposable
{
    public static readonly DirectProperty<DownloadItemView, int> SelectedCountProperty =
        AvaloniaProperty.RegisterDirect<DownloadItemView, int>(
            nameof(SelectedCount),
            view => view.SelectedCount);

    public static readonly DirectProperty<DownloadItemView, object?> DownloadItemsSourceProperty =
        AvaloniaProperty.RegisterDirect<DownloadItemView, object?>(
            nameof(DownloadItemsSource),
            view => view.DownloadItemsSource,
            (view, value) => view.DownloadItemsSource = value);

    public static readonly DirectProperty<DownloadItemView, bool> HasNoDownloadItemProperty =
        AvaloniaProperty.RegisterDirect<DownloadItemView, bool>(
            nameof(HasNoDownloadItem),
            view => view.HasNoDownloadItem);

    public static readonly DirectProperty<DownloadItemView, bool> DeleteLocalFilesProperty =
        AvaloniaProperty.RegisterDirect<DownloadItemView, bool>(
            nameof(DeleteLocalFiles),
            view => view.DeleteLocalFiles,
            (view, value) => view.DeleteLocalFiles = value);

    public static readonly DirectProperty<DownloadItemView, bool> IsExportingProperty =
        AvaloniaProperty.RegisterDirect<DownloadItemView, bool>(
            nameof(IsExporting),
            view => view.IsExporting);

    public static readonly DirectProperty<DownloadItemView, bool> CanExportSelectedProperty =
        AvaloniaProperty.RegisterDirect<DownloadItemView, bool>(
            nameof(CanExportSelected),
            view => view.CanExportSelected);

    private INotifyPropertyChanged? _subscribedItemsSource;

    private bool _isDisposed;

    public DownloadFolderViewModel? Folder => (DataContext as DownloadItemPageViewModel)?.Folder;

    public int SelectedCount
    {
        get;
        private set
        {
            if (SetAndRaise(SelectedCountProperty, ref field, value))
                UpdateCanExportSelected();
        }
    }

    public object? DownloadItemsSource
    {
        get;
        private set => SetAndRaise(DownloadItemsSourceProperty, ref field, value);
    }

    public bool HasNoDownloadItem
    {
        get;
        private set => SetAndRaise(HasNoDownloadItemProperty, ref field, value);
    } = true;

    public bool DeleteLocalFiles
    {
        get;
        set => SetAndRaise(DeleteLocalFilesProperty, ref field, value);
    }

    public bool IsExporting
    {
        get;
        private set
        {
            if (SetAndRaise(IsExportingProperty, ref field, value))
                UpdateCanExportSelected();
        }
    }

    public bool CanExportSelected
    {
        get;
        private set => SetAndRaise(CanExportSelectedProperty, ref field, value);
    }

    public static FuncValueConverter<int, string> SelectionCountLabelConverter { get; } = new(count =>
        count > 0
            ? I18NManager.GetResource(DownloadPageResources.CancelSelectionButtonFormatted, count)
            : I18NManager.GetResource(DownloadPageResources.CancelSelectionButtonDefaultLabel));

    public static FuncValueConverter<int, string> SelectedCountBadgeConverter { get; } = new(count =>
        I18NManager.GetResource(DownloadPageResources.SelectedCountFormatted, count));

    public DownloadItemView() => InitializeComponent();

    public DownloadItemView(DownloadItemPageViewModel viewModel)
        : this()
    {
        DataContext = viewModel;
        if (viewModel.Folder is { } folder)
            Header = folder.Title;
    }

    public void SelectAll() => ListBox.SelectAll();

    public void UnselectAll() => ListBox.UnselectAll();

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (_isDisposed)
            return;

        UpdateItemsSourceSubscription();
        RaiseEvent(new ViewModelDisposalEventArgs(ViewModelDisposal.ViewModelDisposalEvent, this));
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_isDisposed)
            return;

        UpdateItemsSourceSubscription();
        if (DataContext is DownloadItemPageViewModel { Folder: { } folder })
            Header = folder.Title;
    }

    private void DownloadItem_OnOpenIllustrationRequested(DownloadItem sender, DownloadItemViewModel viewModel)
    {
        if (TopLevel.GetTopLevel(this)?.ViewContainer is not { } viewContainer)
            return;

        if (viewModel.Entry is Novel novel)
            viewContainer.CreateNovelPage(novel.Id);
        else
            viewContainer.CreateIllustrationPage(viewModel.Entry);
    }

    private void FilterTextBox_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not DownloadItemPageViewModel vm
            || e.Key is not Key.Enter
            || sender is not TextBox { Text: var filterText })
            return;

        vm.FilterText = filterText;
        vm.CurrentOption = string.IsNullOrWhiteSpace(filterText)
            ? DownloadListOption.AllQueued
            : DownloadListOption.CustomSearch;
    }

    private async void ExportSelectedButton_OnClicked(object? sender, RoutedEventArgs e)
    {
        if (IsExporting || TopLevel.GetTopLevel(this) is not { ViewContainer: { } viewContainer } topLevel)
            return;

        var tasks = GetSelectedEntries()
            .SelectMany(static entry => entry.DownloadItems)
            .Select(static item => item.DownloadTask);
        var files = DownloadExportHelper.CollectExportableFiles(tasks);
        if (files.Count is 0)
        {
            viewContainer.ShowWarning(I18NManager.GetResource(DownloadPageResources.ExportSelectedNoFilesWarning));
            return;
        }

        IsExporting = true;
        try
        {
            var archiveFileName = $"Pixeval_Export_{DateTime.Now:yyyyMMdd_HHmmss}.zip";
            if (PlatformShareHelper.IsNativeShareSupported)
            {
                var exportPath = Path.Combine(AppInfo.TempFolder, "Exports", archiveFileName);
                var packed = await DownloadExportHelper.CreateZipArchiveAsync(files, exportPath);
                if (packed is 0)
                {
                    viewContainer.ShowWarning(I18NManager.GetResource(DownloadPageResources.ExportSelectedNoFilesWarning));
                    return;
                }

                if (await PlatformShareHelper.SharePathAsync(exportPath))
                    viewContainer.ShowSuccess(
                        I18NManager.GetResource(DownloadPageResources.ExportSelectedSuccessFormatted, packed));
                else
                    viewContainer.ShowError(I18NManager.GetResource(DownloadPageResources.ExportSelectedFailed));
                return;
            }

            if (topLevel.StorageProvider is not { } storageProvider)
                return;

            var pickerFile = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                DefaultExtension = "zip",
                SuggestedFileName = Path.GetFileNameWithoutExtension(archiveFileName),
                FileTypeChoices =
                [
                    new("ZIP Archive")
                    {
                        Patterns = ["*.zip"],
                        MimeTypes = ["application/zip"]
                    }
                ]
            });

            if (pickerFile is null)
                return;

            await using var stream = await pickerFile.OpenWriteAsync();
            var desktopPacked = await DownloadExportHelper.CreateZipArchiveAsync(files, stream);
            if (desktopPacked is 0)
                viewContainer.ShowWarning(I18NManager.GetResource(DownloadPageResources.ExportSelectedNoFilesWarning));
            else
                viewContainer.ShowSuccess(
                    I18NManager.GetResource(DownloadPageResources.ExportSelectedSuccessFormatted, desktopPacked));
        }
        catch (Exception ex)
        {
            viewContainer.ShowError(
                I18NManager.GetResource(DownloadPageResources.ExportSelectedFailed),
                ex.Message);
        }
        finally
        {
            IsExporting = false;
        }
    }

    private void PauseAllButton_OnClicked(object? sender, RoutedEventArgs e) =>
        ExecuteForSelectedDownloadTasks(item => item.DownloadTask.Pause());

    private void ResumeAllButton_OnClicked(object? sender, RoutedEventArgs e) =>
        ExecuteForSelectedDownloadTasks(item => item.DownloadTask.Resume());

    private void CancelAllButton_OnClicked(object? sender, RoutedEventArgs e) =>
        ExecuteForSelectedDownloadTasks(item => item.DownloadTask.Cancel());

    private void ResetAllButton_OnClicked(object? sender, RoutedEventArgs e) =>
        ExecuteForSelectedDownloadTasks(item => item.DownloadTask.Reset());

    private void DeleteAllButton_OnClicked(object? sender, RoutedEventArgs e)
    {
        if (SelectedCount is var count and not 0)
        {
            foreach (var item in GetSelectedEntries().SelectMany(entry => entry.DownloadItems))
            {
                if (DeleteLocalFiles)
                {
                    try
                    {
                        item.DownloadTask.Delete();
                    }
                    catch
                    {
                        // A missing or locked local file does not prevent history removal.
                    }
                }

                _ = App.AppViewModel.HistoryPersistHelper.DownloadManager.TryRemoveTask(item.DownloadTask);
            }

            UnselectAll();
            TopLevel.GetTopLevel(this)?.ViewContainer?.ShowSuccess(
                I18NManager.GetResource(DownloadPageResources.DeleteDownloadHistoryRecordsFormatted, count));
        }
    }

    private void SelectAllButton_OnClicked(object? sender, RoutedEventArgs e) => SelectAll();

    private void InvertSelectionButton_OnClicked(object? sender, RoutedEventArgs e)
    {
        var autoScroll = ListBox.AutoScrollToSelectedItem;
        ListBox.AutoScrollToSelectedItem = false;
        try
        {
            using var operation = ListBox.Selection.BatchUpdate();
            for (var i = 0; i < ListBox.Items.Count; i++)
            {
                if (ListBox.Selection.IsSelected(i))
                    ListBox.Selection.Deselect(i);
                else
                    ListBox.Selection.Select(i);
            }
        }
        finally
        {
            ListBox.AutoScrollToSelectedItem = autoScroll;
        }
    }

    private void CancelSelectButton_OnClicked(object? sender, RoutedEventArgs e) => UnselectAll();

    private void UpdateCanExportSelected() => CanExportSelected = SelectedCount > 0 && !IsExporting;

    private void UpdateItemsSourceSubscription()
    {
        UnsubscribeFromItemsSource();
        if (DataContext is not DownloadItemPageViewModel vm)
            return;

        SetDownloadItemsSource(vm.View);
    }

    private void ItemsSource_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ICollection.Count))
            UpdateHasNoDownloadItem();
    }

    private void UpdateHasNoDownloadItem() =>
        HasNoDownloadItem = DownloadItemsSource is not ICollection collection || collection.Count is 0;

    private void SetDownloadItemsSource(object source)
    {
        if (ReferenceEquals(DownloadItemsSource, source))
        {
            UpdateHasNoDownloadItem();
            return;
        }

        UnsubscribeFromItemsSource();
        DownloadItemsSource = source;
        _subscribedItemsSource = source as INotifyPropertyChanged;
        _subscribedItemsSource?.PropertyChanged += ItemsSource_OnPropertyChanged;
        UpdateHasNoDownloadItem();
    }

    private void UnsubscribeFromItemsSource()
    {
        if (_subscribedItemsSource is not null)
            _subscribedItemsSource.PropertyChanged -= ItemsSource_OnPropertyChanged;
        _subscribedItemsSource = null;
    }

    private IReadOnlyList<IDownloadListEntryViewModel> GetSelectedEntries() =>
        [.. ListBox.SelectedItems?.OfType<IDownloadListEntryViewModel>() ?? []];

    private void ExecuteForSelectedDownloadTasks(Action<DownloadItemViewModel> action)
    {
        foreach (var item in GetSelectedEntries())
        foreach (var downloadItem in item.DownloadItems)
            action(downloadItem);
    }

    private void ListBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        SelectedCount = ListBox.SelectedItems?.OfType<IDownloadListEntryViewModel>().Count() ?? 0;

    /// <inheritdoc />
    public void Dispose()
    {
        GC.SuppressFinalize(this);
        if (_isDisposed)
            return;

        _isDisposed = true;
        UnsubscribeFromItemsSource();
        if (DataContext is IDisposable disposable)
            disposable.Dispose();
    }
}
