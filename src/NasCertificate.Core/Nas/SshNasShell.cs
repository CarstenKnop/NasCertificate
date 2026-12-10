using System.Globalization;
using System.Net.Sockets;
using System.Text;
using NasCertificate.Core.Abstractions;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace NasCertificate.Core.Nas;

/// <summary>Opens the SSH connection to the NAS and makes sure the account may work as root.</summary>
public sealed class SshNasShellFactory(IAppLog log) : INasShellFactory
{
    private const string Source = "SSH";

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);

    public async Task<INasShell> ConnectAsync(ShellLogin login, CancellationToken cancellationToken)
    {
        var password = new PasswordAuthenticationMethod(login.Account, login.Password);
        var keyboard = new KeyboardInteractiveAuthenticationMethod(login.Account);

        // Some configurations ask for the password as a "question" instead of offering
        // plain password sign-in. Only a question about the password is answered.
        keyboard.AuthenticationPrompt += (_, e) =>
        {
            foreach (var prompt in e.Prompts)
            {
                if (prompt.Request.Contains("assword", StringComparison.OrdinalIgnoreCase))
                {
                    prompt.Response = login.Password;
                }
            }
        };

        var connection = new ConnectionInfo(login.Host, login.Port, login.Account, password, keyboard)
        {
            Timeout = ConnectTimeout
        };

        var client = new SshClient(connection) { KeepAliveInterval = TimeSpan.FromSeconds(20) };

        string? fingerprint = null;
        var keyChanged = false;

        client.HostKeyReceived += (_, e) =>
        {
            fingerprint = e.FingerPrintSHA256;

            if (login.ExpectedHostKey is { Length: > 0 } expected &&
                !string.Equals(expected, fingerprint, StringComparison.Ordinal))
            {
                keyChanged = true;
                e.CanTrust = false;
            }
        };

        try
        {
            await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            client.Dispose();

            if (keyChanged)
            {
                throw new NasShellException(
                    ShellFailure.HostKeyChanged,
                    "The NAS identifies itself over SSH with a different key than last time. " +
                    "If the NAS was reset or replaced that is expected - otherwise something else is answering at its address.",
                    ex);
            }

            throw ex switch
            {
                SshAuthenticationException =>
                    new NasShellException(
                        ShellFailure.SignInRefused,
                        "The NAS did not accept the account for an SSH sign-in. Only members of the administrators group may use SSH.",
                        ex),
                SocketException or SshOperationTimeoutException or SshConnectionException or TimeoutException or OperationCanceledException =>
                    new NasShellException(
                        ShellFailure.Unreachable,
                        string.Create(CultureInfo.InvariantCulture, $"No SSH service answered at {login.Host} on port {login.Port}."),
                        ex),
                _ =>
                    new NasShellException(ShellFailure.Unreachable, "The SSH connection could not be opened: " + ex.Message, ex)
            };
        }

        log.Trace(Source, "Connected. Host key " + Shorten(fingerprint) + ".");

        var shell = new SshNasShell(client, login.Password, fingerprint ?? string.Empty, log);

        try
        {
            await shell.CheckRootAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await shell.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return shell;
    }

    private static string Shorten(string? fingerprint) =>
        fingerprint is { Length: > 12 } ? fingerprint[..12] + "…" : fingerprint ?? "unknown";
}

/// <summary>
/// A root shell on the NAS over SSH.
/// <para>
/// A script is run as <c>sudo /bin/sh -s</c> and written to that command's input. When
/// <c>sudo</c> wants the password it is the first line of the same input - <c>sudo</c>
/// reads exactly one line and leaves the rest to the shell. Neither the password nor the
/// script is ever part of a command line.
/// </para>
/// </summary>
public sealed class SshNasShell : INasShell
{
    private const string Source = "SSH";

    private const string Begin = ShellResult.Prefix + "begin";

    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(30);

    private readonly SshClient _client;
    private readonly string _password;
    private readonly IAppLog _log;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private bool _passwordless;

    internal SshNasShell(SshClient client, string password, string hostKeyFingerprint, IAppLog log)
    {
        _client = client;
        _password = password;
        _log = log;
        HostKeyFingerprint = hostKeyFingerprint;
    }

    public string HostKeyFingerprint { get; }

    public bool IsConnected => _client.IsConnected;

    /// <summary>Finds out how this account becomes root, and that it may.</summary>
    internal async Task CheckRootAsync(CancellationToken cancellationToken)
    {
        var (exit, _) = await ExecuteAsync("sudo -k -n true 2>&1", null, null, CheckTimeout, cancellationToken).ConfigureAwait(false);

        if (exit == 0)
        {
            _passwordless = true;
            _log.Trace(Source, "Root is available without a password.");
            return;
        }

        var (withPassword, lines) = await ExecuteAsync(
            "sudo -k -S -p '' true 2>&1", Encoding.UTF8.GetBytes(_password + "\n"), null, CheckTimeout, cancellationToken).ConfigureAwait(false);

        if (withPassword == 0)
        {
            _log.Trace(Source, "Root is available with the account's password.");
            return;
        }

        var said = string.Join(' ', lines);

        throw new NasShellException(
            ShellFailure.RootRefused,
            said.Contains("sudoers", StringComparison.OrdinalIgnoreCase)
                ? "The account may sign in over SSH but is not allowed to work as administrator (root) on the NAS. Use an account from the administrators group."
                : "The NAS did not let the account work as administrator (root). Use an account from the administrators group.");
    }

    public async Task<ShellResult> RunAsRootAsync(string script, Action<string>? onLine, TimeSpan timeout, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var input = _passwordless ? script : _password + "\n" + script;
            var command = _passwordless ? "sudo -n /bin/sh -s 2>&1" : "sudo -k -S -p '' /bin/sh -s 2>&1";

            var begun = false;
            var kept = new List<string>();

            // Whatever is printed before the script's own first line - a greeting, a
            // notice from sudo - is not the script speaking and is left out.
            void Receive(string line)
            {
                if (!begun)
                {
                    begun = string.Equals(line.Trim(), Begin, StringComparison.Ordinal);
                    return;
                }

                kept.Add(line);

                if (!ShellResult.IsAnswer(line))
                {
                    onLine?.Invoke(line);
                }
            }

            var (exit, _) = await ExecuteAsync(command, Encoding.UTF8.GetBytes(input), Receive, timeout, cancellationToken).ConfigureAwait(false);

            if (!begun)
            {
                throw new NasShellException(
                    ShellFailure.RootRefused,
                    string.Create(CultureInfo.InvariantCulture, $"The NAS did not start the command as administrator (exit code {exit})."));
            }

            return new ShellResult(exit, kept);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<(int Exit, List<string> Lines)> ExecuteAsync(
        string commandText,
        byte[]? input,
        Action<string>? onLine,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);

        var lines = new List<string>();

        try
        {
            using var command = _client.CreateCommand(commandText);

            var execution = command.ExecuteAsync(limit.Token);

            // Reading starts before anything is written, so a talkative command can never
            // fill the channel and stall.
            var reading = Task.Run(
                () =>
                {
                    using var reader = new StreamReader(command.OutputStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);

                    while (reader.ReadLine() is { } line)
                    {
                        lines.Add(line);
                        onLine?.Invoke(line);
                    }
                },
                CancellationToken.None);

            using (var stdin = command.CreateInputStream())
            {
                if (input is not null)
                {
                    await stdin.WriteAsync(input, limit.Token).ConfigureAwait(false);
                    await stdin.FlushAsync(limit.Token).ConfigureAwait(false);
                }
            }

            if (input is not null)
            {
                Array.Clear(input);
            }

            await execution.ConfigureAwait(false);
            await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None)).ConfigureAwait(false);

            return (command.ExitStatus ?? -1, lines);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new NasShellException(
                ShellFailure.Interrupted,
                string.Create(CultureInfo.InvariantCulture, $"The NAS did not finish within {timeout.TotalMinutes:0.#} minute(s)."));
        }
        catch (Exception ex) when (ex is SshException or SocketException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            throw new NasShellException(ShellFailure.Interrupted, "The SSH connection to the NAS was interrupted: " + ex.Message, ex);
        }
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            if (_client.IsConnected)
            {
                _client.Disconnect();
            }
        }
        catch (Exception ex) when (ex is SshException or SocketException or ObjectDisposedException)
        {
            _log.Trace(Source, "Closing the connection: " + ex.Message);
        }

        _client.Dispose();
        _gate.Dispose();

        return ValueTask.CompletedTask;
    }
}
