using enviro.Factories;
using enviro.Models;
using enviro.Services;
using enviro.Static;
using Microsoft.Extensions.DependencyInjection;
using Velopack;
using Velopack.Locators;

namespace enviro
{
    internal static class Program
    {
        [STAThread]
        public static void Main()
        {
            // Loader hardening first (its contract: first statement of Main): nothing may load
            // a library before the search order is restricted.
            SafeDllLoading.Apply();

            // Velopack bootstrap right after, still before any DI/UI: handles Update.exe-launched
            // args and satisfies the packager's check that this call exists in the entry point.
            // With no hooks it just processes Velopack command-line args and returns.
            VelopackApp.Build().Run();

            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var baseDirectory = AppContext.BaseDirectory;
            var portable = IsPortableLayout(baseDirectory);

            // Built before the container: the crash path must not depend on DI. The portable
            // layout keeps the log inside the app folder; installed keeps it under %APPDATA%.
            var appLog = new AppLog(StoragePaths.LogFile(baseDirectory, portable));

            var version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            appLog.Info($"Enviro {version?.Major}.{version?.Minor}.{version?.Build} started.");

            Exception? lastReported = null;
            var unhandledGate = new object();

            void ReportUnhandled(Exception? exception)
            {
                if (exception is null)
                    return;

                lock (unhandledGate)
                {
                    // One log entry and one dialog per exception, even when both handlers see it.
                    if (ReferenceEquals(exception, lastReported))
                        return;

                    lastReported = exception;
                }

                appLog.Error("Unhandled exception", exception);

                var details = appLog.Level == LogLevel.Off
                    ? "Logging is disabled in the settings, so no details were written."
                    : $"The details were written to:\n{appLog.FilePath}";

                var message = $"Enviro hit an unexpected error. {details}";

                var openForm = Application.OpenForms.Count > 0 ? Application.OpenForms[0] : null;
                if (openForm is { IsDisposed: false, InvokeRequired: true })
                {
                    try
                    {
                        openForm.Invoke(() => DialogHelper.ShowError(message, "Unexpected error"));
                        return;
                    }
                    catch (ObjectDisposedException) { }
                    catch (InvalidOperationException) { }
                }

                DialogHelper.ShowError(message, "Unexpected error");
            }

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) => ReportUnhandled(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) => ReportUnhandled(e.ExceptionObject as Exception);

            var services = new ServiceCollection();

            services.AddSingleton<IAppLog>(appLog);
            services.AddSingleton<IAdminChecker, ProcessAdminChecker>();
            services.AddSingleton(DetectInstalledMode(appLog));
            // One store for every service that touches the live environment.
            services.AddSingleton<IEnvironmentStore, WindowsEnvironmentStore>();
            services.AddSingleton<IEnvService, EnvService>();
            services.AddSingleton<IUndoHistory, UndoHistory>();

            services.AddSingleton<IContextMenuFactory, ContextMenuFactory>();
            services.AddSingleton<IEnvGridFactory, EnvGridFactory>();
            services.AddSingleton<ITabFactory, TabFactory>();

            services.AddSingleton<ICorruptedPathService, CorruptedPathService>();
            services.AddSingleton<IDriftService, DriftService>();

            // One client for every update request; the 10 s bound is the portable path's timeout
            // (the installed feed query is bounded by the checker itself).
            services.AddSingleton(new HttpClient { Timeout = UpdateChecker.RequestTimeout });
            services.AddSingleton<UpdateFeedProvider>();
            services.AddSingleton<IReleaseMetadata, GitHubReleaseMetadata>();
            services.AddSingleton<IUpdateChecker, UpdateChecker>();
            services.AddSingleton<IUpdateInstaller, VelopackInstaller>();
            services.AddSingleton<IEnvAdapter, EnvAdapter>();
            services.AddSingleton<IConfigService, ConfigService>();
            services.AddSingleton<IVariableFileService, VariableFileService>();
            services.AddSingleton<IRegFileService, RegFileService>();

            services.AddSingleton<MetadataRepository>();

            services.AddSingleton<IActionFactory<EnvModel>, EntryFormFactory>();

            // The shell orchestrates an apply through this; it owns no UI.
            services.AddSingleton<ApplyCoordinator>();

            // A factory delegate instead of the container: MainForm resolves nothing itself.
            services.AddSingleton<Func<AboutForm>>(sp => () => sp.GetRequiredService<AboutForm>());

            services.AddTransient<MainForm>();
            services.AddTransient<AboutForm>();

            var provider = services.BuildServiceProvider();

            var configManager = provider.GetRequiredService<IConfigService>();

            // The colour mode is applied per window, so it must be chosen before MainForm exists;
            // a changed setting is therefore only seen on the next start.
            ApplyTheme(configManager.Config.Theme);

            var mainForm = provider.GetRequiredService<MainForm>();

            // Saving config only when it was changed
            Application.ApplicationExit += (s, e) =>
            {
                if (configManager.IsDirty) configManager.Save();
            };

            // A portable copy in a read-only folder can neither save settings nor write the
            // log; say so at startup instead of failing silently on every save.
            if (portable && !StoragePaths.IsWritable(StoragePaths.PortableDataDirectory(baseDirectory)))
            {
                DialogHelper.ShowError(
                    "Enviro cannot write to its own folder, so settings and the log cannot be saved.\n\n" +
                    "Move the Enviro folder somewhere writable (for example your Documents folder) and start it from there.",
                    "Folder is not writable");
            }

            Application.Run(mainForm);
        }

        private static InstallMode DetectInstalledMode(IAppLog log) =>
            new(TryDetectInstalledLayout(AppContext.BaseDirectory, log));

        private static bool TryDetectInstalledLayout(string baseDirectory, IAppLog? log)
        {
            try
            {
                var locator = VelopackLocator.Current;
                return IsInstalledLayout(
                    baseDirectory,
                    locator.UpdateExePath,
                    locator.CurrentlyInstalledVersion is not null);
            }
            catch (Exception ex)
            {
                log?.Error("Install layout detection failed; continuing as the portable layout.", ex);
                return false;
            }
        }

        internal static bool IsInstalledLayout(string baseDirectory, string? updateExePath)
        {
            if (File.Exists(Path.Combine(baseDirectory, ".portable")))
                return false;

            return File.Exists(Path.Combine(baseDirectory, "Update.exe"))
                || (updateExePath is { Length: > 0 } && File.Exists(updateExePath));
        }

        internal static bool IsInstalledLayout(string baseDirectory, string? updateExePath, bool locatorRecognizesInstall) =>
            locatorRecognizesInstall && IsInstalledLayout(baseDirectory, updateExePath);

        internal static bool IsPortableLayout(string baseDirectory, string? updateExePath) =>
            !IsInstalledLayout(baseDirectory, updateExePath);

        internal static bool IsPortableLayout(string baseDirectory) =>
            !TryDetectInstalledLayout(baseDirectory, log: null);

        private static void ApplyTheme(ThemePreference theme)
        {
            // The colour-mode API is experimental; the warning is suppressed here instead of
            // changing the csproj.
#pragma warning disable WFO5001
            Application.SetColorMode(theme switch
            {
                ThemePreference.Light => SystemColorMode.Classic,
                ThemePreference.Dark => SystemColorMode.Dark,
                _ => SystemColorMode.System,
            });
#pragma warning restore WFO5001
        }
    }
}
