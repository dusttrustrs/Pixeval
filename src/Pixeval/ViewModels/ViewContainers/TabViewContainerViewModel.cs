// Copyright (c) Pixeval.
// Licensed under the GPL-3.0 License.

using System;
using System.Threading;
using System.Threading.Tasks;
using AnimatedControls.Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mako;
using Mako.Model;
using Microsoft.Extensions.DependencyInjection;
using Misaki;
using Pixeval.Utilities;
using Pixeval.Utilities.IO.Caching;

namespace Pixeval.ViewModels;

public partial class TabViewContainerViewModel : ViewModelBase, IDisposable
{
    private CancellationTokenSource? _avatarLoadCancellationTokenSource;
    private bool _isDisposed;

    public TabViewContainerViewModel()
    {
        DispatchUserRefreshed(App.AppViewModel.MakoClient.Me);
        App.AppViewModel.MakoClient.TokenRefreshed += OnTokenRefreshed;
    }

    private void OnTokenRefreshed(MakoClient sender, TokenResponse? e) =>
        DispatchUserRefreshed(e?.User);

    private void DispatchUserRefreshed(TokenUser? user)
    {
        if (_isDisposed)
            return;

        if (Dispatcher.UIThread.CheckAccess())
            _ = OnUserRefreshedAsync(user);
        else
            Dispatcher.UIThread.Post(() => _ = OnUserRefreshedAsync(user));
    }

    private static async Task EnsureUiThreadAsync()
    {
        if (!Dispatcher.UIThread.CheckAccess())
            await Dispatcher.UIThread.InvokeAsync(static () => { });
    }

    private async Task OnUserRefreshedAsync(TokenUser? user)
    {
        if (_isDisposed)
            return;

        await EnsureUiThreadAsync();
        if (_isDisposed)
            return;

        _avatarLoadCancellationTokenSource?.Cancel();
        _avatarLoadCancellationTokenSource?.Dispose();
        var cancellationTokenSource = new CancellationTokenSource();
        _avatarLoadCancellationTokenSource = cancellationTokenSource;
        User = user;
        IAnimatedBitmap? avatar = null;
        var avatarUrl = user?.ProfileImageUrls?.Px50X50;
        try
        {
            if (!string.IsNullOrWhiteSpace(avatarUrl))
                avatar = await CacheHelper.GetAnimatedBitmapAsync(
                    IPlatformInfo.Pixiv,
                    avatarUrl,
                    token: cancellationTokenSource.Token);
        }
        catch (OperationCanceledException) when (cancellationTokenSource.IsCancellationRequested)
        {
            return;
        }
        catch (Exception e)
        {
            App.AppViewModel?.AppServiceProvider?.GetService<FileLogger>()
                ?.LogWarning(nameof(OnUserRefreshedAsync), e);
            return;
        }

        await EnsureUiThreadAsync();
        if (_isDisposed || cancellationTokenSource.IsCancellationRequested)
        {
            avatar?.Dispose();
            return;
        }

        var previousAvatar = Avatar;
        Avatar = avatar;
        if (!ReferenceEquals(previousAvatar, avatar))
            previousAvatar?.Dispose();
        if (user is null)
        {
            RestrictedCache = false;
            RestrictedModeIdle = true;
            AiShowCache = false;
            AiShowIdle = true;
            return;
        }

        // await ToggleRestrictedModeAsync(true);
        await RefreshAiShowAsync(cancellationTokenSource);
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
        if (_isDisposed)
            return;

        _isDisposed = true;
        App.AppViewModel.MakoClient.TokenRefreshed -= OnTokenRefreshed;
        _avatarLoadCancellationTokenSource?.Cancel();
        _avatarLoadCancellationTokenSource?.Dispose();
        _avatarLoadCancellationTokenSource = null;
        Avatar?.Dispose();
        Avatar = null;
        User = null;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IdText))]
    [NotifyPropertyChangedFor(nameof(Url))]
    public partial TokenUser? User { get; private set; }

    [ObservableProperty] public partial IAnimatedBitmap? Avatar { get; private set; }

    public string? IdText => User?.Id.ToString();

    public Uri? Url => User?.WebsiteUri;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleRestrictedModeCommand))]
    public partial bool RestrictedModeIdle { get; private set; } = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleAiShowCommand))]
    public partial bool AiShowIdle { get; private set; } = true;

    [ObservableProperty]
    public partial bool RestrictedCache { get; private set; }

    [ObservableProperty] public partial bool AiShowCache { get; private set; }

    [RelayCommand(CanExecute = nameof(AiShowIdle))]
    private Task ToggleAiShowAsync() => ToggleAiShowAsync(false);

    [RelayCommand(CanExecute = nameof(RestrictedModeIdle))]
    private Task ToggleRestrictedModeAsync() => ToggleRestrictedModeAsync(false);

    private async Task ToggleRestrictedModeAsync(bool skipPost)
    {
        if (!RestrictedModeIdle)
            return;
        await EnsureUiThreadAsync();
        RestrictedModeIdle = false;
        try
        {
            var value = skipPost
                ? await App.AppViewModel.MakoClient.GetRestrictedModeSettingsAsync()
                : await App.AppViewModel.MakoClient.PostRestrictedModeSettingsAsync(!RestrictedCache);
            await EnsureUiThreadAsync();
            RestrictedCache = value;
        }
        finally
        {
            await EnsureUiThreadAsync();
            RestrictedModeIdle = true;
        }
    }

    private async Task ToggleAiShowAsync(bool skipPost)
    {
        if (!AiShowIdle)
            return;
        await EnsureUiThreadAsync();
        AiShowIdle = false;
        try
        {
            var value = skipPost
                ? await App.AppViewModel.MakoClient.GetAiShowSettingsAsync()
                : await App.AppViewModel.MakoClient.PostAiShowSettingsAsync(!AiShowCache);
            await EnsureUiThreadAsync();
            AiShowCache = value;
        }
        finally
        {
            await EnsureUiThreadAsync();
            AiShowIdle = true;
        }
    }

    private async Task RefreshAiShowAsync(CancellationTokenSource generation)
    {
        if (!IsCurrentGeneration(generation))
            return;

        await EnsureUiThreadAsync();
        if (!IsCurrentGeneration(generation))
            return;

        AiShowIdle = false;
        try
        {
            var aiShow = await App.AppViewModel.MakoClient.GetAiShowSettingsAsync();
            await EnsureUiThreadAsync();
            if (IsCurrentGeneration(generation))
                AiShowCache = aiShow;
        }
        catch (OperationCanceledException) when (generation.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            App.AppViewModel?.AppServiceProvider?.GetService<FileLogger>()
                ?.LogWarning(nameof(RefreshAiShowAsync), e);
        }
        finally
        {
            await EnsureUiThreadAsync();
            if (IsCurrentGeneration(generation))
                AiShowIdle = true;
        }
    }

    private bool IsCurrentGeneration(CancellationTokenSource generation) =>
        !_isDisposed
        && !generation.IsCancellationRequested
        && ReferenceEquals(_avatarLoadCancellationTokenSource, generation);
}
