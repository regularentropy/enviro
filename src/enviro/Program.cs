using enviro.Factories;
using enviro.Models;
using enviro.Services;
using enviro.Static;
using Microsoft.Extensions.DependencyInjection;
using Velopack;

namespace enviro
{
    internal static class Program
    {

        [STAThread]
        public static void Main()
        {
            // Velopack bootstrap first: handles Update.exe-launched args and satisfies the
            // packager's check that this call exists in the entry point. With no hooks it
            // just processes Velopack command-line args and returns.
            VelopackApp.Build().Run();

            // Loader hardening next: nothing may load a library before the search order is restricted.
            SafeDllLoading.Apply();

            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Built before the container: the crash path must not depend on DI.
            var appLog = new AppLog();

            var version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            appLog.Info($"Enviro {version?.Major}.{version?.Minor}.{version?.Build} started.");

            Exception? lastReported = null;

            void ReportUnhandled(Exception? exception)
            {
                // One log entry and one dialog per exception, even when both handlers see it.
                if (exception is null || ReferenceEquals(exception, lastReported))
                    return;

                lastReported = exception;
                appLog.Error("Unhandled exception", exception);

                var details = appLog.Level == LogLevel.Off
                    ? "Logging is disabled in the settings, so no details were written."
                    : $"The details were written to:\n{appLog.FilePath}";

                DialogHelper.ShowError(
                    $"Enviro hit an unexpected error. {details}",
                    "Unexpected error");
            }

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) => ReportUnhandled(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, e) => ReportUnhandled(e.ExceptionObject as Exception);

            var services = new ServiceCollection();

            services.AddSingleton<IAppLog>(appLog);
            services.AddSingleton(new InstallMode(DetectInstalledMode()));
            services.AddSingleton<IEnvService, EnvService>();
            services.AddSingleton<IUndoHistory, UndoHistory>();

            services.AddSingleton<IContextMenuFactory, ContextMenuFactory>();
            services.AddSingleton<IEnvGridFactory, EnvGridFactory>();
            services.AddSingleton<ITabFactory, TabFactory>();

            services.AddSingleton<ICorruptedPathService, CorruptedPathService>();
            services.AddSingleton<IDriftService, DriftService>();

            services.AddSingleton<IUpdateService, UpdateService>();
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

            Application.Run(mainForm);
        }

        /// <summary>
        /// Detects the Velopack installed layout: Update.exe sitting next to our exe. Any error
        /// means portable mode — the app must never fail to start over the detection.
        /// </summary>
        private static bool DetectInstalledMode()
        {
            try
            {
                return File.Exists(Path.Combine(AppContext.BaseDirectory, "Update.exe"));
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Applies the persisted theme before the first window exists.
        /// </summary>
        /// <param name="theme">The preference read from the settings.</param>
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
