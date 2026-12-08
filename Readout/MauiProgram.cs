using Readout.Core.Connection;
using Readout.Core.Logging;
using Readout.Services;
using Readout.ViewModels;
using Readout.Views;
using Microsoft.Extensions.Logging;
using Plugin.BLE.Abstractions.Contracts;

namespace Readout;

public static class MauiProgram
{
    private const string PreferredMeterKey = "preferred-meter-id";

    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
#if LINUX
        // Microsoft's GTK4 backend (the Readout.Linux head), and its Essentials (Preferences,
        // FileSystem, Clipboard, Launcher…).
        Microsoft.Maui.Platforms.Linux.Gtk4.Hosting.AppHostBuilderExtensions.UseMauiAppLinuxGtk4<App>(builder);
        Microsoft.Maui.Platforms.Linux.Gtk4.Essentials.Hosting.EssentialsHostBuilderExtensions.AddLinuxGtk4Essentials(builder);
#else
        builder.UseMauiApp<App>();
#endif
        builder
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
            });

        var fakeBluetooth = UseFakeBluetooth();
#if LINUX
        // Bluetooth: BlueZ over D-Bus (Plugin.BLE has no Linux backend).
        builder.Services.AddSingleton<Readout.Linux.BlueZ.BlueZBus>();
        builder.Services.AddSingleton<Readout.Linux.BlueZ.BlueZMeterConnection>();
        builder.Services.AddSingleton(sp => new BluetoothAccess(fakeBluetooth
            ? null
            : sp.GetRequiredService<Readout.Linux.BlueZ.BlueZMeterConnection>().GetBluetoothStateAsync));
#else
        // Bluetooth: Plugin.BLE, created lazily (reading Current starts the platform's manager,
        // which on Apple platforms is what shows the permission prompt).
        builder.Services.AddSingleton<IBluetoothLE>(_ => Plugin.BLE.CrossBluetoothLE.Current);
        builder.Services.AddSingleton(sp => new BluetoothAccess(fakeBluetooth
            ? null
            : () => Task.FromResult(sp.GetRequiredService<IBluetoothLE>().State)));
#endif
        // A factory, not the type: the container would pick the constructor that takes meters and
        // hand it none.
        builder.Services.AddSingleton(_ => new SimulatedMeterConnection());
        builder.Services.AddSingleton(_ => new AppSettings(Preferences.Default));
        builder.Services.AddSingleton<IContinuityTone, ContinuityTone>();
        builder.Services.AddSingleton<ContinuityFeedback>();

        builder.Services.AddSingleton(sp =>
        {
            var demo = sp.GetRequiredService<SimulatedMeterConnection>();
            // Simulators and emulators have no Bluetooth: there, Debug builds find a pretend meter
            // of each kind when they scan (also anywhere with READOUT_FAKE_BLE=1).
            IMeterConnection bluetooth = fakeBluetooth
                ? new SimulatedMeterConnection(SimulatedMeterConnection.AllMeters())
#if LINUX
                : sp.GetRequiredService<Readout.Linux.BlueZ.BlueZMeterConnection>();
#else
                : ActivatorUtilities.CreateInstance<BleMeterConnection>(sp);
#endif

            var session = new MeterSession(bluetooth, demo)
            {
                Dispatch = UiThread.Post,
                PreferredMeterId = Preferences.Default.Get<string?>(PreferredMeterKey, null),
                AutoReconnect = sp.GetRequiredService<AppSettings>().AutoReconnect,
            };
            session.PreferredMeterChanged += (_, meter) => Preferences.Default.Set(PreferredMeterKey, meter.Id);
            return session;
        });

        // Saved sessions, and the live recording kept on disk until it's saved or cleared.
        builder.Services.AddSingleton(_ => new SessionStore(Path.Combine(FileSystem.AppDataDirectory, "sessions")));
        builder.Services.AddSingleton(sp => new RecordingAutosave(
            sp.GetRequiredService<MeterSession>().Log,
            Path.Combine(FileSystem.AppDataDirectory, "recording.csv")));

#if MACCATALYST || WINDOWS || LINUX
        // The MCP server for AI assistants, while it's on in Settings.
        builder.Services.AddSingleton<McpHost>();
#endif

        builder.Services.AddSingleton<MeterViewModel>();
        builder.Services.AddTransient<SessionsViewModel>();
        builder.Services.AddTransient<SessionDetailViewModel>();
        builder.Services.AddTransient<SettingsViewModel>();
        builder.Services.AddTransient<ConnectViewModel>();

        builder.Services.AddSingleton<MeterPage>();
        builder.Services.AddTransient<ConnectPage>();
        builder.Services.AddTransient<AboutPage>();
        builder.Services.AddTransient<SessionsPage>();
        builder.Services.AddTransient<SettingsPage>();
        builder.Services.AddTransient<SessionDetailPage>();
        builder.Services.AddTransient<GraphPage>();

#if IOS || MACCATALYST
        // Tint only: the bars keep the system material (Liquid Glass on iOS 26).
        var accent = UIKit.UIColor.FromRGB(0xD9, 0x73, 0x1A);
        UIKit.UITabBar.Appearance.TintColor = accent;
        UIKit.UINavigationBar.Appearance.TintColor = accent;
#endif

#if WINDOWS
        // A WinUI ToggleSwitch is at least 154px wide, with room for an "On"/"Off" label to the
        // right of the knob. Without the label it leaves the knob short of the right edge, out
        // of line with the fields below it. Shrink it to just the knob.
        Microsoft.Maui.Handlers.SwitchHandler.Mapper.AppendToMapping("KnobOnly", (handler, _) =>
        {
            handler.PlatformView.OnContent = null;
            handler.PlatformView.OffContent = null;
            handler.PlatformView.MinWidth = 0;
        });

        // On every tab switch MAUI's Shell sets the tab bar's PaneDisplayMode to Top again (up to
        // three times). WinUI treats each set as a change even when the value is the same: it
        // resets the bar and replays the selection animation, which hides the orange indicator
        // until the first animation ends, so it vanishes mid-slide and pops in late. Let the first
        // call through (MAUI also pins the mode there), then skip the ones that change nothing.
        var tabModeApplied = new System.Runtime.CompilerServices.ConditionalWeakTable<Microsoft.Maui.Controls.Handlers.ShellItemHandler, object>();
        Microsoft.Maui.Controls.Handlers.ShellItemHandler.Mapper.ModifyMapping(Shell.TabBarIsVisibleProperty.PropertyName, (handler, item, previous) =>
        {
            var wanted = ((IShellItemController)item).ShowTabs
                ? Microsoft.UI.Xaml.Controls.NavigationViewPaneDisplayMode.Top
                : Microsoft.UI.Xaml.Controls.NavigationViewPaneDisplayMode.LeftMinimal;
            if (handler.PlatformView is Microsoft.UI.Xaml.Controls.NavigationView nav
                && nav.PaneDisplayMode == wanted
                && tabModeApplied.TryGetValue(handler, out _))
                return;

            previous?.Invoke(handler, item);
            tabModeApplied.AddOrUpdate(handler, true);
        });
#endif

#if LINUX
        // Run from a terminal, the app says what it's doing (the Bluetooth steps especially).
        builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });
        builder.Logging.AddFilter<Microsoft.Extensions.Logging.Console.ConsoleLoggerProvider>(null, LogLevel.Warning);
        builder.Logging.AddFilter<Microsoft.Extensions.Logging.Console.ConsoleLoggerProvider>("Readout", LogLevel.Information);
#endif
#if DEBUG
        builder.Logging.AddDebug();
        builder.Logging.SetMinimumLevel(LogLevel.Debug);
#endif

        var app = builder.Build();
#if MACCATALYST || WINDOWS || LINUX
        _ = app.Services.GetRequiredService<McpHost>().ApplyAsync();
#endif
        return app;
    }

    private static bool UseFakeBluetooth()
    {
#if LINUX
        // In Release too, so the published app can be tried without a meter or a radio.
        return Environment.GetEnvironmentVariable("READOUT_FAKE_BLE") == "1";
#elif DEBUG
        return DeviceInfo.Current.DeviceType == DeviceType.Virtual
            || Environment.GetEnvironmentVariable("READOUT_FAKE_BLE") == "1";
#else
        return false;
#endif
    }
}
