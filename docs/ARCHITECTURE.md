# Architecture

How the code is organised, and the reasons behind the decisions that shaped it.

- [Shape](#shape)
- [Where the certificate work runs](#where-the-certificate-work-runs)
- [The step contract](#the-step-contract)
- [The engine](#the-engine)
- [The session and the settings](#the-session-and-the-settings)
- [Seams](#seams)
- [Talking to DSM](#talking-to-dsm)
- [The root shell and its scripts](#the-root-shell-and-its-scripts)
- [Trust](#trust)
- [Secrets and logging](#secrets-and-logging)
- [The application](#the-application)
- [Testing](#testing)

## Shape

Two projects and a test project:

```
NasCertificate.Core   (net10.0)          everything the wizard knows and does
NasCertificate.App    (net10.0-windows)  the window; binds to Core, decides nothing
NasCertificate.Core.Tests                tests for Core, no network, no NAS
```

`Core` has no reference to WPF or to Windows. The eight steps, the engine that runs them,
the clients for DSM and Cloudflare, the scripts for the NAS and every rule about names,
addresses and secrets live there. `App` is the composition root, the view models and the
XAML. A rule that is worth a test is in `Core`.

```mermaid
flowchart TB
    subgraph App
        VM[View models] --> Runner[WizardRunner]
    end
    subgraph Core
        Runner --> Engine[WizardEngine]
        Engine --> Steps[Eight steps]
        Steps --> Dsm[IDsm]
        Steps --> Access[NasAccess]
        Access --> Shell[INasShell]
        Steps --> CF[ICloudflareDns]
        Steps --> Dns[IDnsLookup]
        Steps --> Probe[ICertificateProbe]
    end
    Dsm -- HTTPS --> NAS[(NAS)]
    Shell -- SSH --> NAS
    CF -- HTTPS --> Cloudflare[(Cloudflare)]
```

## Where the certificate work runs

The wizard does not obtain the certificate itself. It installs a certificate program on the
NAS - acme.sh - and has the NAS do it. The reason is renewal: these certificates live for
weeks, and a renewal that depends on a PC being switched on at the right moment will
eventually be missed. The NAS is always on, so the machine that needs the certificate is
the one that fetches it. The wizard's job ends when the NAS has been shown to renew by
itself.

This decides most of the rest: the wizard needs a root shell once (to install and to
inspect), the token has to live on the NAS, and DSM has to accept certificates from a
program running on the same machine - which acme.sh's Synology hook does with a temporary
administrator account, so that no DSM password is stored.

[Research](RESEARCH.md) has the comparison with the alternative, and the sources.

## The step contract

A step implements `ISetupStep`:

```csharp
Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken);
```

and follows one rule: **look first**. A step finds out whether its outcome already holds and
returns *Done* without changing anything if it does. That one rule gives the wizard its
behaviour - it can be stopped anywhere, closed, started again, and run a second time as a
health check - without any bookkeeping of "how far did we get".

A step ends in one of three ways:

- `Done` - the outcome holds, proven by reading it back;
- `NeedsInput` - the person has to type or choose something; the input goes into the
  session and the step runs again from the top;
- `Failed` - with a message that says what happened and what to do.

Exceptions are for the unexpected. The engine turns the known ones into sentences; a
`NeedsYouException` carries a sentence written for the person.

Steps report through `IStepReporter`: `Info`, `Success` and `Warning` go to the step's list
of what happened, `Working` replaces the status line, `Detail` goes to the log only.

Every step that changes something records the change with the way to reverse it by hand
(`SetupSession.RecordChange`).

## The engine

`WizardEngine` runs the steps in order, from the first that is not complete, until one needs
the person, fails, or the last one completes. It keeps the state of each step, publishes
status and activity as events, and knows nothing about windows. *Check again* resets a step
and everything after it.

Everything the engine publishes - status lines and activity - passes the secret registry
first; the log has its own filter in front. A step cannot leak a secret by reporting it.

## The session and the settings

`SetupSession` is what one run knows: what the person typed and what the steps found out.
It holds the password and the token while they are needed and is never saved.

`WizardSettings` is the little that survives between runs - addresses, names, fingerprints,
and the note that SSH still has to be switched off - stored as JSON by `JsonSettingsStore`.
It has no field a secret could go into, and a test says so.

The settings are a convenience, not a source of truth. Whether the record exists, whether
the certificate is valid, whether the task is there: each step asks the NAS, DSM, Cloudflare
or DNS. The settings only answer what cannot be asked - which name was approved, which
certificate was trusted, who switched SSH on.

## Seams

Everything outside the process is behind an interface, so the steps can be tested without
any of it:

| Interface | Stands for | Real implementation |
|-----------|-----------|---------------------|
| `IDsm` | DSM's Web API | `DsmClient` |
| `INasShellFactory`, `INasShell` | A root shell on the NAS | `SshNasShellFactory`, `SshNasShell` (SSH.NET) |
| `ICloudflareDns` | Cloudflare's API for zones and records | `CloudflareDnsClient` |
| `IDnsLookup` | Public DNS | `DohDnsLookup` (DNS over HTTPS) |
| `ISystemResolver` | This PC's own name lookup | `SystemResolver` |
| `ICertificateProbe` | A TLS connection that reports the certificate | `CertificateProbe` |
| `ISettingsStore` | The settings file | `JsonSettingsStore` |
| `ITimeline` | Clock and waiting | `SystemTimeline` |
| `IAppLog` | The log | Serilog, behind `RedactingAppLog` |
| `IBrowserLauncher` | Opening a page | `ShellBrowserLauncher` |

`NasAccess` sits between the steps and the first two: it keeps the DSM session alive,
switches SSH on and off, opens and reuses the shell, and runs the inspection.

## Talking to DSM

`DsmClient` speaks DSM's Web API. On sign-in it asks DSM which functions it offers and in
which versions (`SYNO.API.Info`) and uses what it is told, not what a document says. Every
request after that is a form POST, so nothing - least of all the password - appears in an
address.

The API is not public for most of what the wizard needs, so every use follows the same
pattern: **try, read back, fall back**.

- Switching SSH: the API; if refused at the end, DSM's command-line tool from the root
  shell; if that fails too, a reminder for the person.
- The scheduled task: the API with DSM's password confirmation; if refused, the same
  parameters through DSM's command-line tool (`synowebapi`) as root; if refused, the page
  shows the task to create by hand.
- The default certificate: the API; if refused, instructions - and the retry notices when
  the tick was set by hand.

A success is believed only after it has been read back: the certificate list is read again,
the task list is read again, and what DSM presents is checked with a fresh TLS connection.

The import of the certificate itself is not done by the wizard at all, but by acme.sh's
deploy hook on the NAS - because that is what will do it at every renewal, and the first
hand-over is the test of the later ones.

## The root shell and its scripts

`NasScripts` holds every script the wizard runs on the NAS, as text. They share a frame:

- A script is run as `sudo /bin/sh -s` and **written to the shell's input**. Nothing secret
  is ever part of a command line.
- It announces itself (`@@begin`), reports facts as lines of the form `@@key=value`, and
  ends with `@@done`. `ShellResult` reads those; a script that did not reach `@@done` was
  interrupted, and its findings are not believed.
- Everything else a script prints is narrative: shown line by line while it runs, with the
  certificate program's date prefix removed and certificate bodies left out.
- Values placed into a script are validated against strict patterns first - a host name, a
  token alphabet, 32 hex digits - and the script builder refuses anything else. There is no
  escaping to get wrong, because nothing that would need escaping is let through.

`NasScripts.Inspect` is the wizard's eyes: one read-only script that reports tools, network
reachability, what acme.sh has configured, the certificate's fingerprint and dates, and the
last run of the task. `NasState` is its parsed form, and most steps start by asking for it.

`AcmeOutput` knows the failures acme.sh reports that a person can do something about, and
turns each into a sentence. An unknown failure is shown as it is.

## Trust

`NasTrust` decides whether a server may be sent the password: a certificate Windows trusts,
a pinned fingerprint, or - once the home name is known - a trusted chain that covers the
home name. The same object backs the certificate callback of the HTTP handler used for DSM,
so the rule cannot be bypassed by a code path that forgets to ask.

`PrivateAddress` and `NasAddress` make sure only a home-network address is ever published.
`HomeRecord` marks the wizard's DNS record with a comment, and `RecordStep` treats every
address record without that mark as somebody else's.

## Secrets and logging

Two layers, described in [Security](SECURITY.md#the-log):

- `SecretRegistry` holds the exact secrets in use. Steps add a secret the moment they
  receive it and before they use it.
- `Redactor` removes anything shaped like a secret.

`RedactingAppLog` wraps the real log with both. The engine applies the registry to
everything it shows. The token is referred to by `Redactor.Fingerprint`.

## The application

`App.xaml.cs` is the composition root: it builds the service container, wires the real
implementations - or, in a showcase, stand-ins - and on exit tries to leave the NAS as it
was found if a run was interrupted.

`WizardRunner` moves the engine's events onto the UI thread. `MainViewModel` owns the step
list, the diagram and the log panel; each step has a view model, and the five steps that
ask for something have their own (`InputStepViewModels.cs`) with a matching template in
`StepViews.xaml`. Passwords and tokens are read from a `PasswordBox` in code-behind, handed
to the view model once, and the box is cleared; they are never bound.

`StepText` holds the explanations, the manual instructions and the plan shown before the
first change. `ShowcaseDirector` puts the window into prepared states with invented data.

State is always shown as a word and a glyph, never by colour alone.

## Testing

The tests cover `Core` and run with `dotnet test`, offline, in a few seconds.

- **Rules and parsers** - names, addresses, tokens, script output, DSM's replies - are
  tested directly, with tables of cases.
- **Clients** are tested against a stub HTTP handler: what is sent, how replies are read,
  and that nothing secret is logged.
- **Scripts** are tested as text: what they contain, what they must never contain, and that
  hostile input does not reach them.
- **Steps** run against `TestWorld`: an in-memory DSM, NAS, Cloudflare, DNS and clock that
  are wired together the way the real ones depend on each other - deploying on the NAS adds
  the certificate to DSM, DSM's default certificate decides what a probe sees, a created
  record shows up in DNS. Each step is tested for the normal path, for "already done", and
  for every failure it has a message for.
- **Whole runs** drive the real engine through all eight real steps, answer the questions a
  person would be asked, run a second time, and check that the second run changes nothing
  and that no secret is left in the log, the settings or on screen.
- **The repository guard** reads the source tree and fails on anything that looks like a
  credential, a private address, an e-mail address or a personal path.

The real SSH connection and the real DSM are the parts no unit test reaches; they are what
the fall-backs, the read-backs and the messages are for.
