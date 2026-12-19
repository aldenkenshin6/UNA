using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using UNAFinal.Core;
using UNAFinal.Core.Data;
using UNAFinal.Services;
using UNAFinal.Services.Charts;
#if WINDOWS
using Microsoft.Maui.LifecycleEvents;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using WinRT.Interop;
#endif

namespace UNAFinal
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                });

            builder.Services.AddMauiBlazorWebView();

            var dbSettings = UnaConnectionResolver.Resolve(AppContext.BaseDirectory, FileSystem.AppDataDirectory, "UnaDatabase");
            if (dbSettings.Provider == UnaDatabaseProvider.Sqlite)
            {
                var rawSqlitePath = dbSettings.ConnectionString.StartsWith("Data Source=", StringComparison.OrdinalIgnoreCase)
                    ? dbSettings.ConnectionString["Data Source=".Length..].Trim()
                    : dbSettings.ConnectionString;
                if (Path.GetDirectoryName(rawSqlitePath) is { Length: > 0 } sqliteDir)
                    Directory.CreateDirectory(sqliteDir);
            }

            var mlOverride = Environment.GetEnvironmentVariable("UNA_ML_ARTIFACT_DIR");
            var mlArtifactDir = string.IsNullOrWhiteSpace(mlOverride)
                ? Path.Combine(FileSystem.AppDataDirectory, "ml-artifacts")
                : mlOverride.Trim();
            Directory.CreateDirectory(mlArtifactDir);
            System.Diagnostics.Debug.WriteLine($"[UNA] Database target: {UnaConnectionResolver.MaskSafeTarget(dbSettings)}");
            builder.Services.AddUnaDatabase(dbSettings, mlArtifactDir);
            builder.Services.AddSingleton<BreadcrumbService>();
            builder.Services.AddScoped<FileSaveService>();
            builder.Services.AddScoped<IChartService, ChartService>();

#if DEBUG
            builder.Services.AddBlazorWebViewDeveloperTools();
            builder.Logging.AddDebug();
#endif

#if WINDOWS
            builder.ConfigureLifecycleEvents(events =>
            {
                events.AddWindows(windows =>
                {
                    windows.OnWindowCreated(window =>
                    {
                        var hwnd = WindowNative.GetWindowHandle(window);
                        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
                        var appWindow = AppWindow.GetFromWindowId(windowId);

                        if (appWindow.Presenter is OverlappedPresenter presenter)
                            presenter.Maximize();

                        if (AppWindowTitleBar.IsCustomizationSupported())
                        {
                            var tb = appWindow.TitleBar;
                            var navy = Windows.UI.Color.FromArgb(255, 11, 24, 54);
                            var navyHover = Windows.UI.Color.FromArgb(255, 27, 48, 88);
                            var white = Windows.UI.Color.FromArgb(255, 255, 255, 255);
                            var muted = Windows.UI.Color.FromArgb(255, 180, 195, 220);

                            tb.BackgroundColor = navy;
                            tb.ForegroundColor = white;
                            tb.InactiveBackgroundColor = navy;
                            tb.InactiveForegroundColor = muted;
                            tb.ButtonBackgroundColor = navy;
                            tb.ButtonForegroundColor = white;
                            tb.ButtonHoverBackgroundColor = navyHover;
                            tb.ButtonHoverForegroundColor = white;
                            tb.ButtonPressedBackgroundColor = navyHover;
                            tb.ButtonPressedForegroundColor = white;
                            tb.ButtonInactiveBackgroundColor = navy;
                            tb.ButtonInactiveForegroundColor = muted;
                        }
                    });
                });
            });
#endif

            var app = builder.Build();
            var factory = app.Services.GetRequiredService<IDbContextFactory<UnaDbContext>>();
            // Run initialization on a thread-pool thread so async SQL Server I/O cannot deadlock the WinUI SynchronizationContext.
            Task.Run(() => DatabaseSeeder.InitializeAsync(factory)).GetAwaiter().GetResult();
            return app;
        }
    }
}
