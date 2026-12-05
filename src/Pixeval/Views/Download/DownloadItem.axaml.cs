// Copyright (c) Pixeval.
// Licensed under the GPL-3.0 License.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using FluentIcons.Common;
using Pixeval.I18N;
using Pixeval.Models.Download;
using Pixeval.Utilities;
using Pixeval.ViewModels;

namespace Pixeval.Views.Download;

public partial class DownloadItem : UserControl
{
    public event Action<DownloadItem, DownloadItemViewModel>? OpenIllustrationRequested;

    public DownloadItem() => InitializeComponent();

    private DownloadItemViewModel? ViewModel => DataContext as DownloadItemViewModel;

    private async void ActionButton_OnClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;

        if (vm.ActionButtonSymbol is Symbol.Open)
        {
            if (PlatformShareHelper.IsNativeShareSupported)
                await ShareTaskOutputsAsync(vm, vm.DownloadTask.OpenLocalDestination);
            else
                await OpenPathAsync(vm.DownloadTask.OpenLocalDestination);
        }
        else
            vm.ExecutePrimaryAction();
    }

    private void ResetItem_OnClicked(object? sender, RoutedEventArgs e)
    {
        ViewModel?.DownloadTask.Reset();
    }

    private void CancelDownloadItem_OnClicked(object? sender, RoutedEventArgs e)
    {
        ViewModel?.DownloadTask.Cancel();
    }

    private async void OpenDownloadLocationItem_OnClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;

        if (PlatformShareHelper.IsNativeShareSupported)
        {
            var fallbackDir = Path.GetDirectoryName(vm.DownloadTask.OpenLocalDestination);
            await ShareTaskOutputsAsync(vm, fallbackDir ?? vm.DownloadTask.OpenLocalDestination);
            return;
        }

        var path = Path.GetDirectoryName(vm.DownloadTask.OpenLocalDestination);
        if (!string.IsNullOrWhiteSpace(path))
            await OpenPathAsync(path);
    }

    private async void CopyImagePathItem_OnClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm
            || TopLevel.GetTopLevel(this) is not { Clipboard: { } clipboard, ViewContainer: { } viewContainer })
            return;

        var path = vm.DownloadTask.OpenLocalDestination;
        if (string.IsNullOrWhiteSpace(path))
            return;

        await clipboard.SetTextAsync(path);
        viewContainer.ShowSuccess(I18NManager.GetResource(MiscResources.Copied));
    }

    private void GoToPageItem_OnClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;

        OpenIllustrationRequested?.Invoke(this, vm);
    }

    private async void CheckErrorMessageInDetail_OnClicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm)
            return;

        if (TopLevel.GetTopLevel(this)?.ViewContainer is { } viewContainer)
            _ = await viewContainer.CreateAcknowledgementAsync(
                I18NManager.GetResource(DownloadItemResources.ErrorMessageDialogTitle),
                vm.DownloadTask.ErrorMessage);
    }

    private async Task ShareTaskOutputsAsync(DownloadItemViewModel vm, string fallbackPath)
    {
        var viewContainer = TopLevel.GetTopLevel(this)?.ViewContainer;
        try
        {
            IReadOnlyList<string> files = DownloadExportHelper.CollectExportableFiles([vm.DownloadTask]);
            if (files.Count > 0 && PlatformShareHelper.SharePathsAsync is { } sharePathsAsync)
            {
                if (await sharePathsAsync(files))
                    return;
            }

            var target = vm.DownloadTask.OpenLocalDestination;
            if ((File.Exists(target) || Directory.Exists(target))
                && await PlatformShareHelper.SharePathAsync(target))
                return;

            if (!string.IsNullOrWhiteSpace(fallbackPath)
                && (File.Exists(fallbackPath) || Directory.Exists(fallbackPath))
                && await PlatformShareHelper.SharePathAsync(fallbackPath))
                return;

            viewContainer?.ShowError(
                I18NManager.GetResource(DownloadItemResources.ActionButtonContentOpen),
                vm.DownloadTask.OpenLocalDestination);
        }
        catch
        {
            viewContainer?.ShowError(
                I18NManager.GetResource(DownloadItemResources.ActionButtonContentOpen),
                vm.DownloadTask.OpenLocalDestination);
        }
    }

    private async Task OpenPathAsync(string path)
    {
        if (PlatformShareHelper.IsNativeShareSupported && await PlatformShareHelper.SharePathAsync(path))
            return;

        if (TopLevel.GetTopLevel(this) is not { Launcher: { } launcher })
            return;

        try
        {
            var info = new DirectoryInfo(path);
            if (info.Exists)
            {
                _ = await launcher.LaunchDirectoryInfoAsync(info);
                return;
            }

            var file = new FileInfo(path);
            if (file.Exists)
            {
                _ = await launcher.LaunchFileInfoAsync(file);
                return;
            }

            TopLevel.GetTopLevel(this)?.ViewContainer?.ShowError(
                I18NManager.GetResource(DownloadItemResources.ActionButtonContentOpen),
                path);
        }
        catch
        {
            TopLevel.GetTopLevel(this)?.ViewContainer?.ShowError(
                I18NManager.GetResource(DownloadItemResources.ActionButtonContentOpen),
                path);
        }
    }
}
