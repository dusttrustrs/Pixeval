using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Mako;
using Mako.Model;
using Mako.Net.EndPoints;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Pixeval.AppManagement;
using Pixeval.ViewModels;
using Pixeval.Views.Home;
using Pixeval.Views.ViewContainers;
using WebApiClientCore;

namespace Pixeval.Tests;

[TestClass]
[DoNotParallelize]
public sealed class MobileViewContainerTest
{
    public sealed class MobileTestApplication
    {
        public static AppBuilder BuildAvaloniaApp() =>
            AppBuilder.Configure<App>()
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
    }

    private sealed class StubOkJsonHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"user_ai_show_settings":{"show_ai":false}}""", Encoding.UTF8, "application/json")
            });
    }

    [TestMethod]
    public async Task TokenRefreshedFromThreadPoolShouldNotCrashMobileViewContainer()
    {
        var appProperty = typeof(App).GetProperty(nameof(App.AppViewModel), BindingFlags.Public | BindingFlags.Static)!;
        var previousApp = appProperty.GetValue(null);
        await using var session = HeadlessUnitTestSession.StartNew(typeof(MobileTestApplication));
        try
        {
            await session.Dispatch(async () =>
            {
                // Intercept Pixiv AppAPI calls so RefreshAiShowAsync completes deterministically without hitting the network.
                var makoClient = App.AppViewModel.MakoClient;
                var httpOptions = makoClient.Provider.GetRequiredService<IOptionsMonitor<HttpClientFactoryOptions>>();
                var appApi = typeof(MakoClient).Assembly.GetType("Mako.Net.EndPoints.IAppApiEndPoint", throwOnError: true)!;
                httpOptions.Get(HttpApi.GetName(appApi)).HttpMessageHandlerBuilderActions.Add(
                    builder => builder.PrimaryHandler = new StubOkJsonHandler());

                var container = new MobileViewContainer();
                var window = new Window { Width = 390, Height = 844, Content = container };
                window.Show();
                Dispatcher.UIThread.RunJobs();

                var vm = (TabViewContainerViewModel) container.DataContext!;
                var onTokenRefreshed = typeof(TabViewContainerViewModel).GetMethod(
                    "OnTokenRefreshed",
                    BindingFlags.Instance | BindingFlags.NonPublic)!;

                var response = TokenResponse.CreateDefault();
                response.User.Id = 42;
                response.User.Name = "MobileTestUser";
                response.User.ProfileImageUrls.Px50X50 = "";

                var unobservedErrors = new List<Exception>();
                void OnUnobserved(object? _, UnobservedTaskExceptionEventArgs args)
                {
                    unobservedErrors.Add(args.Exception);
                    args.SetObserved();
                }

                TaskScheduler.UnobservedTaskException += OnUnobserved;
                try
                {
                    // Simulate PixivTokenProvider.RequestTokenAsync firing TokenRefreshed from a ConfigureAwait(false) ThreadPool thread.
                    await Task.Run(() =>
                    {
                        Assert.IsNull(SynchronizationContext.Current);
                        onTokenRefreshed.Invoke(vm, [makoClient, response]);
                    });

                    for (var i = 0; i < 20 && vm.User?.Id != 42; i++)
                    {
                        Dispatcher.UIThread.RunJobs();
                        await Task.Delay(15);
                    }

                    Dispatcher.UIThread.RunJobs();
                    Assert.AreEqual(42, vm.User?.Id);

                    await Task.Run(() => onTokenRefreshed.Invoke(vm, [makoClient, null]));
                    for (var i = 0; i < 20 && vm.User is not null; i++)
                    {
                        Dispatcher.UIThread.RunJobs();
                        await Task.Delay(15);
                    }

                    Dispatcher.UIThread.RunJobs();
                    Assert.IsNull(vm.User);
                }
                finally
                {
                    TaskScheduler.UnobservedTaskException -= OnUnobserved;
                    window.Close();
                    Dispatcher.UIThread.RunJobs();
                }

                Assert.IsEmpty(unobservedErrors);
            }, CancellationToken.None);
        }
        finally
        {
            if (App.AppViewModel is { } created && !ReferenceEquals(created, previousApp))
                await created.DisposeAsync();
            appProperty.SetValue(null, previousApp);
        }
    }

    [TestMethod]
    public async Task NavigateToHomePageOnMobileLayoutShouldSucceed()
    {
        var appProperty = typeof(App).GetProperty(nameof(App.AppViewModel), BindingFlags.Public | BindingFlags.Static)!;
        var previousApp = appProperty.GetValue(null);
        await using var session = HeadlessUnitTestSession.StartNew(typeof(MobileTestApplication));
        try
        {
            await session.Dispatch(() =>
            {
                var container = new MobileViewContainer();
                var window = new Window { Width = 390, Height = 844, Content = container };
                window.Show();
                Dispatcher.UIThread.RunJobs();

                try
                {
                    var home = new HomePage();
                    container.NavigateTo(home);
                    Dispatcher.UIThread.RunJobs();

                    Assert.IsTrue(home.IsMobileLayout);
                    Assert.IsTrue(container.HasCurrentPage);
                }
                finally
                {
                    window.Close();
                    Dispatcher.UIThread.RunJobs();
                }

                return Task.CompletedTask;
            }, CancellationToken.None);
        }
        finally
        {
            if (App.AppViewModel is { } created && !ReferenceEquals(created, previousApp))
                await created.DisposeAsync();
            appProperty.SetValue(null, previousApp);
        }
    }
}
