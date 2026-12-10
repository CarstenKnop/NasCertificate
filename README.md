# NAS Certificate

**A certificate your browser trusts, for your Synology NAS at home - set up for you, step by step.**

![Platform: Windows 10 and 11](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D4)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![C# 14](https://img.shields.io/badge/C%23-14-239120)
![User interface: WPF, MVVM](https://img.shields.io/badge/UI-WPF%20%C2%B7%20MVVM-5C2D91)
![Tests: xUnit v3](https://img.shields.io/badge/tests-xUnit%20v3-2E7D32)
[![Licence: MIT](https://img.shields.io/badge/licence-MIT-F2C744)](LICENSE)

NAS Certificate is a Windows wizard that gets a Synology NAS a free
[Let's Encrypt](https://letsencrypt.org/) certificate for a name on your own domain, installs
it in DSM as the default certificate and lets the NAS renew it by itself - **without opening
a single port to the internet**. Afterwards `https://nas-lan.example.com:5001` opens DSM at
home in any browser, with the padlock and without a warning.

The wizard does the work. You sign in to your NAS, choose a name, and create one API token at
Cloudflare. Everything else - the DNS record, the certificate program on the NAS, the
certificate, its installation in DSM, the daily renewal check and the proof that it all works
- happens by itself, and every step explains what it is doing and why.

![The finished wizard: all eight steps done and the address DSM now opens at](docs/images/finished.png)

<sub>All names, addresses and accounts in the screenshots are examples.</sub>

## Contents

- [What it looks like](#what-it-looks-like)
- [How it works](#how-it-works)
- [The eight steps](#the-eight-steps)
- [Features](#features)
- [What you need](#what-you-need)
- [Getting started](#getting-started)
- [Using it](#using-it)
- [Safety in short](#safety-in-short)
- [Undoing it](#undoing-it)
- [When something does not work](#when-something-does-not-work)
- [Documentation](#documentation)
- [Project layout](#project-layout)
- [Built with](#built-with)
- [Limits](#limits)
- [Contributing](#contributing)
- [Licence](#licence)
- [Author](#author)

## What it looks like

**Your turn, when it has to be you.** Step 3 needs an API token that only you can create. The
wizard opens Cloudflare's page with the form filled in and says what to click.

![Step 3: instructions for creating the Cloudflare API token and a button that opens the page](docs/images/step-3-token.png)

**The wizard works, you watch.** In step 5 the NAS asks Let's Encrypt for the certificate. The
list under *What happened* shows what the NAS reports, line by line.

![Step 5: the NAS asks Let's Encrypt for the certificate; the lines it reports are listed](docs/images/step-5-certificate.png)

<details>
<summary>More screenshots</summary>

**Step 1 - the address of the NAS and an administrator's sign-in**

![Step 1: address of the NAS, administrator name and password](docs/images/step-1-connect.png)

**Step 2 - the home name, and the plan before anything is changed**

![Step 2: the home name is checked and the list of what will happen is shown](docs/images/step-2-home-name.png)

**Step 7 - the daily renewal check, created and tested once**

![Step 7: the renewal task was created and a test run ended without errors](docs/images/step-7-renewal.png)

</details>

## How it works

```mermaid
flowchart LR
    Browser["Your browser<br/>at home"] -- "HTTPS, inside your home" --> NAS["Your NAS<br/>DSM on port 5001"]
    NAS -- "asks for a certificate" --> LE["Let's Encrypt"]
    LE -- "checks the proof" --> CF["Cloudflare DNS<br/>your domain"]
    NAS -. "places the proof<br/>with your token" .-> CF
```

A certificate is issued for a name, not for an address. So the NAS gets a name on a domain
you own - `nas-lan.example.com`, say - as a DNS record at Cloudflare that points to the
address the NAS has **at home**. That address is private: from the internet it leads nowhere.

Let's Encrypt wants proof that the name is yours. Normally it would call your server, which
needs open ports. Here the proof goes through DNS instead: a small certificate program on the
NAS ([acme.sh](https://github.com/acmesh-official/acme.sh)) places a short-lived record at
Cloudflare, Let's Encrypt reads it, and the record is removed again. The NAS only ever makes
*outgoing* connections.

The same program hands each new certificate to DSM and is started once a day by DSM's Task
Scheduler, so the certificate renews without you.

## The eight steps

| # | Step | What the wizard does | What you do |
|---|------|----------------------|-------------|
| 1 | Connect to the NAS | Checks the address is on your home network, remembers the certificate DSM presents, signs in, checks administrator rights and DSM 7 | Type the address, an administrator's name and password |
| 2 | Choose the home name | Checks the domain is at Cloudflare, the name is not in use and no CAA record keeps Let's Encrypt out; shows the plan | Type a name such as `nas-lan.example.com`, press **Start the setup** |
| 3 | Create the DNS record | Creates one A record: DNS only, pointing at the NAS; waits until public DNS shows it | Create an API token at Cloudflare and paste it |
| 4 | Prepare the NAS | Switches SSH on if it was off, checks tools and internet access, installs acme.sh | Nothing |
| 5 | Get the certificate | Hands the token to the NAS, which asks Let's Encrypt and proves the name through DNS | Nothing |
| 6 | Install it in DSM | Imports the certificate, makes it the default, moves the services over, checks what DSM presents | Nothing |
| 7 | Schedule the renewal | Creates a daily task in DSM, starts it once and reads its result | Nothing - or ask for a real renewal as proof |
| 8 | Finish and verify | Switches SSH off again, signs out, forgets the password; then opens the name from this PC and checks the certificate | Nothing |

Every step first checks whether its result is already in place and changes nothing if it is,
so the wizard can be stopped, closed and started again at any point. A second run is a health
check: it asks for the password, looks, and reports.

## Features

- **Does the work itself** - DNS record, certificate program, certificate, installation in
  DSM, renewal task. You type a password, a name and a token.
- **Explains everything** - each step says what it does and why, lists what happened, and has
  instructions for doing the same by hand.
- **Looks before it changes** - nothing is changed until you have read the plan and pressed
  **Start the setup**; a step whose result is in place reports *Done* and touches nothing.
- **Never touches a name that is in use** - a name that already has an address record the
  wizard did not create is refused. The record of a name you use for something else is
  neither changed nor deleted.
- **Private addresses only** - the record it creates points to a home-network address and has
  Cloudflare's proxy switched off. A public address is refused.
- **Leaves the NAS as it found it** - SSH is switched on only if it was off and switched off
  again at the end, even if the window was closed in between.
- **No password stored anywhere** - renewals sign in to DSM with an account that exists for
  one request. The only secret that stays is the Cloudflare token, on the NAS, readable by
  root only.
- **Proof, not hope** - the renewal task is started once and its result read; on request a
  real renewal is carried out and the new certificate checked from this PC.
- **A record of every change** - the last step lists what was changed and the complete way
  back.
- **A diagnostic log without secrets** - in the window and in a file, with passwords, tokens
  and keys removed before anything is written.

## What you need

- Windows 10 or 11 with the [.NET 10 SDK](https://dotnet.microsoft.com/download) to build and run.
- A Synology NAS with **DSM 7**, reachable from this PC on your home network, and an account
  in its administrators group.
- A domain of your own whose DNS is at Cloudflare (a free account is enough).
- Outgoing internet access for the NAS. No port forwarding, no QuickConnect, no DDNS.

## Getting started

Get the source, then in its folder:

```powershell
dotnet run --project src/NasCertificate.App
```

The wizard starts with step 1. To build everything and run the tests:

```powershell
dotnet build
```

```powershell
dotnet test
```

**Just want to look?** The showcase presents the window with example data. It contacts
nothing, reads nothing and saves nothing - the screenshots on this page were made with it:

```powershell
dotnet run --project src/NasCertificate.App -- --showcase done
```

The scenes are `connect`, `name`, `token`, `issue`, `renewal` and `done`.

## Using it

1. **Sign in.** Type the address you use for DSM at home, an administrator's name and the
   password. With two-factor sign-in, DSM asks for the six-digit code as well.
2. **Type the home name**, for example `nas-lan.example.com` - a *new* name, not one you
   already use. Read the plan and press **Start the setup**.
3. **Create the API token.** Press **Open Cloudflare's token page**, change *All zones* to
   your domain, create the token and paste it into the wizard.
4. Watch steps 4 to 7 run. Getting the certificate takes a minute or two.
5. The last step opens the name from this PC and shows the address. Press **Open DSM in the
   browser** - and bookmark it.

The [user guide](docs/USER-GUIDE.md) walks through each step, what happens at renewal time,
and how to take everything back.

## Safety in short

- **You type every secret yourself, in the wizard.** The password stays in memory until the
  last step and is never written to a file or to the log. The token goes to the NAS and is
  then forgotten on this PC.
- **The password is sent only to your NAS.** On first contact the wizard remembers the
  fingerprint of the certificate DSM presents; from then on it signs in only to a server that
  presents the same one - or, after the set-up, a trusted certificate for your home name.
- **Nothing is exposed.** No port is opened. The DNS record holds a private address, which
  tells the internet nothing it can reach. The name of the NAS does become public, in DNS and
  in the certificate transparency logs - choose a name you do not mind being seen.
- **The token can do one thing:** edit DNS records of one domain. Where it is kept and what
  that means is described in [docs/SECURITY.md](docs/SECURITY.md).
- **The browser is opened for two kinds of address only:** Cloudflare's dashboard and your
  home name.
- **No secrets in this repository.** Everything the application keeps lives under
  `%LOCALAPPDATA%\NasCertificate`. A test scans the source tree for tokens, private
  addresses, e-mail addresses and personal paths.
- **No telemetry, no update check.** The application talks to your NAS, to Cloudflare and to
  public DNS - nothing else.

## Undoing it

Nothing the wizard does is permanent. In short: delete the task in DSM's Task Scheduler,
make the previous certificate the default again and delete the new one, remove the folder
`/usr/local/share/.acme.sh` on the NAS, delete the DNS record and the API token at
Cloudflare. The wizard's last page lists exactly these steps with the names from your
set-up, and the [user guide](docs/USER-GUIDE.md#undoing-everything) has the full procedure.

## When something does not work

Every problem message says what the wizard found and what to do next, and **Check again**
re-runs a step at any time. The log - **Diagnostic log** at the bottom of the window, and
**Open the log folder** - shows every request with its result and never contains a secret.

[Troubleshooting](docs/TROUBLESHOOTING.md) lists the messages step by step.

## Documentation

| Document | What is in it |
|----------|---------------|
| [User guide](docs/USER-GUIDE.md) | The journey step by step, living with it, undoing it all |
| [Troubleshooting](docs/TROUBLESHOOTING.md) | What each problem message means and what to do |
| [Security](docs/SECURITY.md) | What becomes public, what is stored where, how secrets are handled |
| [Configuration](docs/CONFIGURATION.md) | The files the application keeps, the command line, what is set on the NAS |
| [Architecture](docs/ARCHITECTURE.md) | How the code is organised and why |
| [Tech sheet](docs/TECH-SHEET.md) | Versions, packages, interfaces and limits on one page |
| [Research](docs/RESEARCH.md) | The facts the design rests on, with sources |
| [Specification](docs/SPECIFICATION.md) | Goals, requirements and acceptance criteria |
| [Plan](docs/PLAN.md) | Solution shape, risks and build order |
| [Tasks](docs/TASKS.md) | The work breakdown and its status |
| [Changelog](CHANGELOG.md) | What changed in each version |

## Project layout

```
NasCertificate.slnx
├── src/
│   ├── NasCertificate.Core/       Logic without any user interface (net10.0)
│   │   ├── Abstractions/          The seams: log, clock, browser
│   │   ├── Cloudflare/            DNS records, tokens, public DNS lookups, the home name
│   │   ├── Dsm/                   DSM's Web API: sign-in, SSH switch, certificates, tasks
│   │   ├── Nas/                   The root shell, the scripts it runs, what they report
│   │   ├── Net/                   The NAS address, the TLS probe, trust on first use
│   │   ├── Security/              Removal of secrets from everything shown or logged
│   │   └── Wizard/                Engine, session, settings, the eight steps, the undo guide
│   └── NasCertificate.App/        WPF application (net10.0-windows)
│       ├── Themes/                Colours, type scale, control styles
│       ├── Services/              Logging, browser, showcase
│       ├── Converters/            State to colour, glyph and word
│       ├── ViewModels/            One per step, plus the window's
│       └── Views/                 The window and the step templates
├── tests/
│   └── NasCertificate.Core.Tests/ More than 750 xUnit tests for the Core library
└── docs/                          Guides, design documents, screenshots
```

## Built with

C# 14 on .NET 10, WPF with MVVM ([CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet)),
[SSH.NET](https://github.com/sshnet/SSH.NET) for the administrator connection,
[Serilog](https://serilog.net/) for diagnostics and [xUnit](https://xunit.net/) for tests.
On the NAS the work is done by [acme.sh](https://github.com/acmesh-official/acme.sh) with its
Cloudflare DNS plug-in and its Synology DSM deploy hook.

## Limits

- Windows only, and it needs the .NET 10 SDK: there is no installer yet.
- Synology DSM 7 only. Other NAS systems, and DSM 6, are not supported.
- The domain's DNS must be at Cloudflare. Other DNS providers are not supported.
- One name per NAS, and an IPv4 address on the home network.
- The name works **at home only**. Away from home it leads nowhere; that is the point. For
  access from outside use a VPN or a tunnel - that is a different tool.
- Devices that do not use your home network's DNS - or sit behind a DNS filter that removes
  private addresses from answers ("DNS rebind protection") - cannot look the name up until an
  exception is added. The last step detects this on this PC and says so.
- The wizard uses SSH once, for the set-up. An account that is not allowed to become root
  with `sudo` cannot be used.
- English only.

## Contributing

Bug reports and suggestions are welcome as issues. For a bug, the relevant lines of the
diagnostic log help most - it contains no secrets, but it does contain your home name and
the address of your NAS, so replace those before posting. Pull requests should keep
`dotnet build` free of warnings and `dotnet test` green; logic belongs in
`NasCertificate.Core` with a test beside it.

## Licence

Released under the [MIT Licence](LICENSE).

## Author

Carsten Knop
