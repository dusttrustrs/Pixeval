// Copyright (c) Pixeval.
// Licensed under the GPL-3.0 License.

using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using Pixeval.AppManagement;
using Pixeval.I18N;
using Pixeval.Models.Download;
using Pixeval.Models.Subscriptions;
using Pixeval.Utilities;
using Pixeval.ViewModels;

namespace Pixeval.Views.Download;

public partial class DownloadFolderListView : ContentPage, IDisposable
{
    public static readonly DirectProperty<DownloadFolderListView, bool> HasNoFolderProperty =
        AvaloniaProperty.RegisterDirect<DownloadFolderListView, bool>(
            nameof(HasNoFolder),
            view => view.HasNoFolder);

    public static readonly DirectProperty<DownloadFolderListView, int> SelectedFolderCountProperty =
        AvaloniaProperty.RegisterDirect<DownloadFolderListView, int>(
            nameof(SelectedFolderCount),
            view => view.SelectedFolderCount);

    private INotifyPropertyChanged? _subscribedItemsSource;
    private bool _isDisposed;
    private bool _isExporting;

    public bool HasNoFolder
    {
        get;
        private set => SetAndRaise(HasNoFolderProperty, ref field, value);
    } = true;

    public int SelectedFolderCount
    {
        get;
        private set => SetAndRaise(SelectedFolderCountProperty, ref field, value);
    }

    public DownloadFolderListView() => InitializeComponent();

    public DownloadFolderListView(DownloadFolderPageViewModel viewModel)
        : this()
    {
        DataContext = viewModel;
    }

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
    }

    private async void DownloadFolder_OnOpenRequested(DownloadFolder sender, DownloadFolderViewModel folder)
    {
        if (DataContext is not DownloadFolderPageViewModel vm
            || !IsInNavigationPage
            || Parent is not NavigationPage frame)
            return;

        await frame.PushAsync(new DownloadItemView(new DownloadItemPageViewModel(vm.PageViewModel, folder)));
    }

    private void SelectAllButton_OnClicked(object? sender, RoutedEventArgs e)
    {
        FolderListBox.SelectionMode = SelectionMode.Multiple;
        FolderListBox.SelectAll();
    }

    private void CancelSelectionButton_OnClicked(object? sender, RoutedEventArgs e)
    {
        FolderListBox.UnselectAll();
        FolderListBox.SelectionMode = SelectionMode.Single;
    }

    private void FolderListBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        SelectedFolderCount = FolderListBox.SelectedItems?.OfType<DownloadFolderViewModel>().Count() ?? 0;

    private async void ExportSelectedButton_OnClicked(object? sender, RoutedEventArgs e)
    {
        if (_isExporting
            || DataContext is not DownloadFolderPageViewModel vm
            || TopLevel.GetTopLevel(this) is not { ViewContainer: { } viewContainer } topLevel)
            return;

        IReadOnlyList<DownloadFolderViewModel> selected =
            [.. FolderListBox.SelectedItems?.OfType<DownloadFolderViewModel>() ?? []];
        var folders = selected.Count > 0 ? selected : [.. vm.View];
        var tasks = folders.SelectMany(static f => f.DownloadItems).Select(static i => i.DownloadTask);
        var files = DownloadExportHelper.CollectExportableFiles(tasks);
        if (files.Count is 0)
        {
            viewContainer.ShowWarning(I18NManager.GetResource(DownloadPageResources.ExportSelectedNoFilesWarning));
            return;
        }

        _isExporting = true;
        try
        {
            var archiveFileName = $"Pixeval_Subscriptions_{DateTime.Now:yyyyMMdd_HHmmss}.zip";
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
            _isExporting = false;
        }
    }

    private void ResumeAll_OnClicked(object? sender, RoutedEventArgs e) =>
        ExecuteForFolder(sender, item => item.DownloadTask.Resume());

    private void PauseAll_OnClicked(object? sender, RoutedEventArgs e) =>
        ExecuteForFolder(sender, item => item.DownloadTask.Pause());

    private void CancelAll_OnClicked(object? sender, RoutedEventArgs e) =>
        ExecuteForFolder(sender, item => item.DownloadTask.Cancel());

    private void ResetAll_OnClicked(object? sender, RoutedEventArgs e) =>
        ExecuteForFolder(sender, item => item.DownloadTask.Reset());

    private static void SyncSubscription_OnClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: DownloadFolderViewModel { Subscription: var subscription } })
            return;

        App.AppViewModel.QueueWorkSubscriptionSync(subscription);
    }

    private static async void RemoveSubscription_OnClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: DownloadFolderViewModel { Subscription: var subscription } })
            return;

        _ = await App.AppViewModel.AppServiceProvider
            .GetRequiredService<IWorkSubscriptionService>()
            .TryRemoveAsync(subscription.HistoryEntryId);
    }

    private static void ExecuteForFolder(object? sender, Action<DownloadItemViewModel> action)
    {
        if (sender is not MenuItem { Tag: DownloadFolderViewModel folder })
            return;

        foreach (var item in folder.DownloadItems)
            action(item);
    }

    private void UpdateItemsSourceSubscription()
    {
        UnsubscribeFromItemsSource();
        if (DataContext is not DownloadFolderPageViewModel vm)
            return;

        _subscribedItemsSource = vm.View;
        _subscribedItemsSource.PropertyChanged += ItemsSource_OnPropertyChanged;
        UpdateHasNoFolder();
    }

    private void ItemsSource_OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ICollection.Count))
            UpdateHasNoFolder();
    }

    private void UpdateHasNoFolder() =>
        HasNoFolder = DataContext is DownloadFolderPageViewModel { View: { Count: 0 } };

    private void UnsubscribeFromItemsSource()
    {
        _subscribedItemsSource?.PropertyChanged -= ItemsSource_OnPropertyChanged;
        _subscribedItemsSource = null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        GC.SuppressFinalize(this);
        if (_isDisposed)
            return;

        _isDisposed = true;
        UnsubscribeFromItemsSource();
    }
}
