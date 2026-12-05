using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.iOS;
using CoreGraphics;
using Foundation;
using Pixeval.AppManagement;
using Pixeval.Models.Extensions;
using Pixeval.Utilities;
using UIKit;

namespace Pixeval.iOS;

// The UIApplicationDelegate for the application. This class is responsible for launching the
// User Interface of the application, as well as listening (and optionally responding) to
// application events from iOS.
[Register("AppDelegate")]
#pragma warning disable CA1711 // Identifiers should not have incorrect suffix
public partial class AppDelegate : AvaloniaAppDelegate<App>
#pragma warning restore CA1711 // Identifiers should not have incorrect suffix
{
    private NSObject? _didEnterBackgroundObserver;

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        PlatformExtensionRegistrar.RegisterBuiltInHosts = static (service, logger) =>
            _ = service.TryRegisterBuiltInHost(Extensions.Downloaders.Aria2.ExtensionsHost.Current, logger, out _);

        PlatformShareHelper.SharePathsAsync = SharePathsOnIosAsync;

        PlatformHapticsHelper.LightImpact = static () =>
            NSRunLoop.Main.BeginInvokeOnMainThread(static () =>
            {
                using var generator = new UIImpactFeedbackGenerator(UIImpactFeedbackStyle.Light);
                generator.Prepare();
                generator.ImpactOccurred();
            });

        PlatformHapticsHelper.SelectionChanged = static () =>
            NSRunLoop.Main.BeginInvokeOnMainThread(static () =>
            {
                using var generator = new UISelectionFeedbackGenerator();
                generator.Prepare();
                generator.SelectionChanged();
            });

        _didEnterBackgroundObserver ??= UIApplication.Notifications.ObserveDidEnterBackground(
            static (_, _) => AppInfo.SaveContext());

        return base.CustomizeAppBuilder(builder)
            .WithPixevalFonts();
    }

    private static Task<bool> SharePathsOnIosAsync(IReadOnlyList<string> paths)
    {
        var tcs = new TaskCompletionSource<bool>();
        NSRunLoop.Main.BeginInvokeOnMainThread(() =>
        {
            try
            {
                var items = CollectShareItems(paths);
                if (items.Length is 0)
                {
                    _ = tcs.TrySetResult(false);
                    return;
                }

                var presenter = GetTopViewController();
                if (presenter is null)
                {
                    _ = tcs.TrySetResult(false);
                    return;
                }

                var activityController = new UIActivityViewController(items, null);
                if (activityController.PopoverPresentationController is { } popover && presenter.View is { } view)
                {
                    popover.SourceView = view;
                    popover.SourceRect = new CGRect(view.Bounds.GetMidX(), view.Bounds.GetMidY(), 1, 1);
                    popover.PermittedArrowDirections = 0;
                }

                presenter.PresentViewController(activityController, true, null);
                _ = tcs.TrySetResult(true);
            }
            catch
            {
                _ = tcs.TrySetResult(false);
            }
        });
        return tcs.Task;
    }

    private static NSObject[] CollectShareItems(IReadOnlyList<string> paths)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var urls = new List<NSObject>();

        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
                continue;

            if (File.Exists(path))
            {
                var full = Path.GetFullPath(path);
                if (seen.Add(full))
                    urls.Add(NSUrl.FromFilename(full));
                continue;
            }

            if (!Directory.Exists(path))
                continue;

            var addedAnyChild = false;
            try
            {
                foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    var full = Path.GetFullPath(file);
                    if (seen.Add(full))
                    {
                        urls.Add(NSUrl.FromFilename(full));
                        addedAnyChild = true;
                        if (urls.Count >= 100)
                            break;
                    }
                }
            }
            catch
            {
                // Ignore inaccessible subfolders
            }

            if (!addedAnyChild)
            {
                var fullDir = Path.GetFullPath(path);
                if (seen.Add(fullDir))
                    urls.Add(NSUrl.FromFilename(fullDir));
            }

            if (urls.Count >= 100)
                break;
        }

        return [.. urls];
    }

    private static UIViewController? GetTopViewController()
    {
        UIWindow? keyWindow = null;
        foreach (var scene in UIApplication.SharedApplication.ConnectedScenes)
        {
            if (scene is UIWindowScene windowScene)
            {
                keyWindow = windowScene.Windows.FirstOrDefault(static w => w.IsKeyWindow)
                            ?? windowScene.Windows.FirstOrDefault();
                if (keyWindow is not null)
                    break;
            }
        }

        var controller = keyWindow?.RootViewController;
        while (controller?.PresentedViewController is { } presented)
            controller = presented;

        return controller;
    }
}
