# Tech sheet

The facts on one page.

## Product

| | |
|---|---|
| Name | NAS Certificate |
| Purpose | A trusted Let's Encrypt certificate for a Synology NAS at a home-only name, without opening ports |
| Kind | Windows desktop wizard, eight steps |
| Version | 1.0.0 |
| Licence | MIT |
| Author | Carsten Knop |

## Platform

| | |
|---|---|
| Runs on | Windows 10 and 11 |
| Runtime | .NET 10 |
| Language | C# 14, nullable reference types on |
| User interface | WPF, MVVM |
| Build | .NET SDK 10, `dotnet build`, solution file `NasCertificate.slnx` |
| Tests | `dotnet test`, Microsoft.Testing.Platform |

## Packages

| Package | Version | Used for |
|---------|---------|----------|
| CommunityToolkit.Mvvm | 8.4.2 | Observable properties and commands |
| Microsoft.Extensions.DependencyInjection | 10.0.12 | Composition root |
| SSH.NET | 2026.0.1 | The administrator connection to the NAS |
| Serilog | 4.4.0 | Diagnostic log |
| Serilog.Sinks.File | 7.0.0 | Daily log files |
| Serilog.Sinks.Debug | 3.0.0 | Debugger output |
| xunit.v3 | 4.0.1 | Tests |

Versions are managed centrally in `Directory.Packages.props`.

## Projects

| Project | Target | Contents |
|---------|--------|----------|
| `NasCertificate.Core` | `net10.0` | Steps, engine, clients, scripts, rules. No user interface |
| `NasCertificate.App` | `net10.0-windows` | Window, view models, composition |
| `NasCertificate.Core.Tests` | `net10.0` | More than 750 tests, offline |

## What it talks to

| Party | How | What for |
|-------|-----|----------|
| The NAS, DSM | HTTPS, DSM Web API (`/webapi/entry.cgi`), default port 5001 | Sign-in, SSH switch, certificates, Task Scheduler |
| The NAS, shell | SSH, port as configured in DSM (default 22), then `sudo` | Installing and running the certificate program, inspection |
| Cloudflare API | HTTPS, `api.cloudflare.com/client/v4`, bearer token | Token check, zone, one DNS record |
| Public DNS | DNS over HTTPS, `cloudflare-dns.com` | Name checks: zone, name servers, CAA, existing answers |
| This PC's resolver | Operating system | Looking up the NAS and the home name |
| Browser | Shell | Cloudflare's dashboard, the home name - nothing else |

The NAS itself talks to Let's Encrypt (ACME v2), to Cloudflare's API and, once, to GitHub.

## DSM API functions used

`SYNO.API.Info`, `SYNO.API.Auth`, `SYNO.DSM.Info`,
`SYNO.Core.Terminal`, `SYNO.Core.Certificate.CRT`, `SYNO.Core.Certificate.Service`,
`SYNO.Core.TaskScheduler` and `SYNO.Core.TaskScheduler.Root`, `SYNO.Core.User.PasswordConfirm`.
Versions are taken from what the NAS reports.

## On the NAS

| | |
|---|---|
| Certificate program | acme.sh 3.1.7 (3.1.4 or later is kept if already present) |
| Location | `/usr/local/share/.acme.sh`, root only |
| Authority | Let's Encrypt, production |
| Validation | DNS-01 with acme.sh's Cloudflare plug-in (`dns_cf`) |
| Key | RSA 2048 |
| Hand-over to DSM | acme.sh deploy hook `synology_dsm`, temporary administrator per run |
| Renewal | DSM Task Scheduler, task `NAS Certificate renewal`, root, daily at 03:*mm* |
| Renewal timing | Decided by the authority (ACME Renewal Information) |

## At Cloudflare

| | |
|---|---|
| Record | A, home name, private IPv4 address, DNS only, automatic TTL, marked by comment |
| Token | Created by the person; *Zone - DNS - Edit* for one zone |

## On this PC

| | |
|---|---|
| Settings | `%LOCALAPPDATA%\NasCertificate\settings.json` - no secrets |
| Logs | `%LOCALAPPDATA%\NasCertificate\logs\nas-certificate-<yyyyMMdd>.log`, 14 days, 16 MB per file |
| Command line | `--showcase <connect|name|token|issue|renewal|done>` |

## Time limits

| Operation | Limit |
|-----------|-------|
| TLS probe | 15 seconds |
| SSH connect | 20 seconds |
| Inspection of the NAS | 2 minutes |
| Leaving the NAS tidy when the window is closed | 25 seconds |

## Limits

- Synology DSM 7 only; DNS at Cloudflare only.
- One home name per NAS; IPv4; private address ranges only.
- The administrator account must be able to use `sudo`.
- English user interface.
- No installer; runs from source with the .NET SDK.
