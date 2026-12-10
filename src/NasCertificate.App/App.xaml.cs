using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using NasCertificate.App.Services;
using NasCertificate.App.ViewModels;
using NasCertificate.App.Views;
using NasCertificate.Core.Abstractions;
using NasCertificate.Core.Cloudflare;
using NasCertificate.Core.Dsm;
using NasCertificate.Core.Nas;
using NasCertificate.Core.Net;
using NasCertificate.Core.Security;
using NasCertificate.Core.Wizard;
using NasCertificate.Core.Wizard.Steps;

namespace NasCertificate.App;

public partial class App : Application
{
    private readonly SecretRegistry _secrets = new();

    private Serilog.Core.Logger? _serilog;
    private ServiceProvider? _services;
    private IAppLog _log = NullAppLog.Instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        try
        {
            // The log exists before anything else, so that start-up itself is recorded.
            _serilog = SerilogAppLog.CreateLogger();

            var uiLog = new UiAppLog(Dispatcher);

            // Every sink sits behind the filter: the secrets in use are removed by value,
            // anything else that looks like one by shape. Nothing secret reaches the file
            // or the window.
            _log = new RedactingAppLog(new CompositeAppLog(new SerilogAppLog(_serilog), uiLog), _secrets);

            var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
            _log.Info("App", "NAS Certificate " + version + " starting. Log files are in " + AppPaths.LogFolder);

            BindingErrorListener.Attach(_log);

            var options = StartupOptions.Parse(e.Args);

            if (options.IsShowcase)
            {
                _log.Info("App", "Showcase \"" + options.Showcase + "\": example data only - nothing is contacted, read or saved.");
            }

            _services = BuildServices(uiLog, version, options);

            var window = _services.GetRequiredService<MainWindow>();
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Error("App", "Start-up failed: " + ex);
            _serilog?.Dispose();

            MessageBox.Show(
                "NAS Certificate could not start.\n\n" + ex.Message + "\n\nDetails are in the log folder:\n" + AppPaths.LogFolder,
                "NAS Certificate",
                MessageBoxButton.OK,
                MessageBoxImage.Error);

            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            if (_services is not null)
            {
                _services.GetRequiredService<WizardRunner>().Stop();

                if (!_services.GetRequiredService<StartupOptions>().IsShowcase)
                {
                    // Leave the NAS as it was found, but never hang the exit on it.
                    Task.Run(LeaveNasAsync).Wait(TimeSpan.FromSeconds(25));
                }
            }

            _log.Info("App", "NAS Certificate closed.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warning("App", "Shutting down was not clean: " + ex.Message);
        }
        finally
        {
            _secrets.Clear();
            _services?.Dispose();
            _serilog?.Dispose();
        }

        base.OnExit(e);
    }

    /// <summary>
    /// Closing the window in the middle of the set-up must not leave SSH switched on: if the
    /// wizard switched it on and is still signed in, it switches it off on the way out.
    /// Whatever cannot be done now is remembered and done by the next run.
    /// </summary>
    private async Task LeaveNasAsync()
    {
        var services = _services!;
        var session = services.GetRequiredService<SetupSession>();
        var dsm = services.GetRequiredService<IDsm>();

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(22));

        try
        {
            if (dsm.IsSignedIn && services.GetRequiredService<ISettingsStore>().Load().SshEnabledByWizard)
            {
                var outcome = await services.GetRequiredService<NasAccess>().CloseAsync(session, null, limit.Token).ConfigureAwait(false);

                _log.Info("App", outcome == SshOutcome.SwitchedOff
                    ? "Switched SSH on the NAS off again before closing."
                    : "SSH on the NAS could not be switched off before closing; the next run will do it.");
            }

            await NasAccess.DropShellAsync(session).ConfigureAwait(false);
            await dsm.SignOutAsync(limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warning("App", "Leaving the NAS was not clean: " + ex.Message);
        }

        session.Password = null;
        session.CloudflareToken = null;
    }

    private ServiceProvider BuildServices(UiAppLog uiLog, string version, StartupOptions options)
    {
        var services = new ServiceCollection();

        services.AddSingleton(options);
        services.AddSingleton<ShowcaseDirector>();
        services.AddSingleton(_log);
        services.AddSingleton(_secrets);
        services.AddSingleton(uiLog);
        services.AddSingleton(Dispatcher);
        services.AddSingleton<ITimeline>(SystemTimeline.Instance);
        services.AddSingleton<NasTrust>();

        // For Cloudflare and public DNS: certificates are checked the ordinary way. No
        // automatic redirects and no cookie jar - nothing is carried from one request to
        // the next.
        services.AddSingleton(_ =>
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                ConnectTimeout = TimeSpan.FromSeconds(30),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            };

            return Named(new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(100) }, version);
        });

        // For DSM: the NAS starts out with a certificate nothing can validate, so this
        // connection is accepted only with the certificate remembered on first contact -
        // or one this PC trusts for the home name.
        services.AddSingleton<IDsm>(provider =>
        {
            var trust = provider.GetRequiredService<NasTrust>();

            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = false,
                ConnectTimeout = TimeSpan.FromSeconds(20),
                PooledConnectionLifetime = TimeSpan.FromMinutes(2)
            };

            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) => trust.Accepts(certificate, errors);

            return new DsmClient(Named(new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(100) }, version), _log);
        });

        // Settings from earlier runs. A showcase neither reads nor writes anything on this PC.
        if (options.IsShowcase)
        {
            services.AddSingleton<ISettingsStore, ShowcaseSettingsStore>();
        }
        else
        {
            services.AddSingleton<ISettingsStore>(_ => new JsonSettingsStore(AppPaths.SettingsFile, _log));
        }

        services.AddSingleton(provider => CreateSession(provider.GetRequiredService<ISettingsStore>().Load()));

        // Windows-specific pieces.
        services.AddSingleton<IBrowserLauncher, ShellBrowserLauncher>();

        // The network, as seen from this PC.
        services.AddSingleton<ICertificateProbe, TlsCertificateProbe>();
        services.AddSingleton<ISystemResolver, SystemResolver>();
        services.AddSingleton<IDnsLookup, DohDnsLookup>();
        services.AddSingleton<ICloudflareDns, CloudflareDnsClient>();

        // The NAS.
        services.AddSingleton<INasShellFactory, SshNasShellFactory>();
        services.AddSingleton<NasAccess>();

        // The eight steps, in the order they run. In a showcase each one is replaced by a
        // stand-in that has its name and does nothing.
        AddStep<ConnectStep>(services, options);
        AddStep<NameStep>(services, options);
        AddStep<RecordStep>(services, options);
        AddStep<PrepareStep>(services, options);
        AddStep<IssueStep>(services, options);
        AddStep<InstallStep>(services, options);
        AddStep<RenewalStep>(services, options);
        AddStep<FinishStep>(services, options);

        services.AddSingleton<WizardEngine>();
        services.AddSingleton<WizardRunner>();

        services.AddSingleton<StepViewModelFactory>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider();
    }

    private static HttpClient Named(HttpClient http, string version)
    {
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NasCertificate", version));
        return http;
    }

    private static void AddStep<TStep>(ServiceCollection services, StartupOptions options)
        where TStep : class, ISetupStep
    {
        if (options.IsShowcase)
        {
            services.AddSingleton<TStep>();
            services.AddSingleton<ISetupStep>(provider => new ShowcaseStep(provider.GetRequiredService<TStep>()));
        }
        else
        {
            services.AddSingleton<ISetupStep, TStep>();
        }
    }

    private static SetupSession CreateSession(WizardSettings settings)
    {
        var session = new SetupSession
        {
            NasAddressInput = settings.NasAddress,
            AccountInput = settings.Account,
            HomeNameInput = settings.HomeName
        };

        // The plan was approved for this very name in an earlier run.
        if (settings.ApprovedName.Length > 0 &&
            HomeName.TryNormalize(settings.HomeName, out var name, out _) &&
            string.Equals(name, settings.ApprovedName, StringComparison.OrdinalIgnoreCase))
        {
            session.ChangesApproved = true;
            session.ApprovalIsFor = settings.ApprovedName;
        }

        return session;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Keep the window alive: the wizard's state is worth more than a clean crash.
        _log.Error("App", "Unhandled error on the UI thread: " + e.Exception);
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        _log.Error("App", "Fatal error: " + e.ExceptionObject);
        _serilog?.Dispose();
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        _log.Warning("App", "A background task failed unobserved: " + e.Exception.GetBaseException().Message);
        e.SetObserved();
    }
}
