# Configuration

The application has no configuration file to edit. It remembers a few things between runs,
writes a log, and takes one command-line switch. This page describes those, and - for
reference - what the wizard sets on the NAS and at Cloudflare.

- [Where things are](#where-things-are)
- [settings.json](#settingsjson)
- [The log files](#the-log-files)
- [The command line](#the-command-line)
- [What the wizard sets on the NAS](#what-the-wizard-sets-on-the-nas)
- [What the wizard sets at Cloudflare](#what-the-wizard-sets-at-cloudflare)

## Where things are

Everything the application keeps is under `%LOCALAPPDATA%\NasCertificate`, typically
`C:\Users\<you>\AppData\Local\NasCertificate`:

```
NasCertificate\
├── settings.json
└── logs\
    └── nas-certificate-<yyyyMMdd>.log
```

Deleting the folder makes the application forget everything. Nothing in it is secret.

## settings.json

Written by the wizard as it goes. There is normally no reason to edit it.

| Entry | Meaning |
|-------|---------|
| `NasAddress` | Address and port of the NAS as last used, e.g. `192.0.2.10:5001` |
| `Account` | Name of the administrator account - the name only |
| `HomeName` | The home name, e.g. `nas-lan.example.com` |
| `ApprovedName` | The name for which **Start the setup** was pressed. Another name asks again |
| `ZoneId` | Cloudflare's identifier of the domain |
| `RecordName` | The name whose DNS record the wizard has put in place |
| `PinnedCertificates` | Fingerprints of the certificates of the NAS that are trusted for the sign-in |
| `SshHostKey` | Fingerprint of the SSH host key seen on the first connection |
| `SshEnabledByWizard` | `true` while the wizard has switched SSH on and not yet off again |
| `PreviousDefaultCertificate` | Name of the certificate DSM used before, for the undo guide |

A file that cannot be read is ignored with a warning in the log, and the wizard starts as
if for the first time. Entries from other versions are ignored.

Two entries are worth knowing about:

- Delete `SshHostKey` after reinstalling DSM, when the NAS legitimately has a new host key.
- Delete `PinnedCertificates` to make the next sign-in a first contact again.

### Address formats

Step 1 accepts an IP address or a name, with or without `https://` and a port:
`192.0.2.10`, `192.0.2.10:5001`, `https://diskstation.local:5001`. Without a port, 5001 is
used. Port 5000 and `http://` are refused - that is DSM's unencrypted address.

Step 2 accepts a host name with or without `https://`, a port or a path; it is reduced to
the name and written in lower case.

## The log files

One file per day, kept for 14 days, at most 16 MB each. A line looks like this:

```
2026-12-10 20:32:11.482 +01:00 [INF] [issue] Using CA: https://acme-v02.api.letsencrypt.org/directory
```

The source in the second pair of brackets is the step (`connect`, `name`, `record`,
`prepare`, `issue`, `install`, `renewal`, `finish`) or the component (`App`, `Wizard`,
`DSM`, `Cloudflare`, `NAS`, `SSH`, `Settings`, `Browser`). Levels are `DBG`, `INF`, `WRN` and `ERR`.

The log contains no password, token or key - see [Security](SECURITY.md#the-log). It does
contain your home name and the address of your NAS.

## The command line

The application takes one optional switch.

| Switch | What it does |
|--------|--------------|
| `--showcase <scene>` | Presents the window with example data: `connect`, `name`, `token`, `issue`, `renewal` or `done`. An unknown or missing scene shows `done`. |

```powershell
dotnet run --project src/NasCertificate.App -- --showcase token
```

In a showcase nothing is contacted, nothing is read from `settings.json`, and nothing is
saved. Every step answers "This is a showcase - nothing was contacted or changed", and the
names and addresses on screen are made up (`nas-lan.example.com`, `192.0.2.10`). It exists
for looking at the interface and for making screenshots that are safe to publish - the
pictures in the README were made this way. Only the log file is written as usual; it
records that a showcase was shown.

## What the wizard sets on the NAS

These are the values the wizard writes, not settings of this application.

| Where | What | Value |
|-------|------|-------|
| DSM, Terminal & SNMP | SSH service | Switched on for the set-up if it was off; switched off again at the end |
| `/usr/local/share/.acme.sh` | Certificate program | acme.sh, a pinned release; folder readable by root only |
| acme.sh account configuration | `CF_Token`, `CF_Zone_ID` | Your token and the domain's Zone ID |
| acme.sh certificate | Authority, key, validation | Let's Encrypt, RSA 2048, DNS-01 through Cloudflare |
| acme.sh deploy settings | Hook | `synology_dsm`, with a temporary administrator per hand-over; reaches DSM at `http://localhost:5000`, or at `https://<home name>:5001` when DSM redirects to HTTPS |
| DSM, Security, Certificate | New certificate | Description `NAS Certificate - <home name>`, set as default; the services of the previous default moved to it |
| DSM, Task Scheduler | New task | `NAS Certificate renewal`, user `root`, daily at 03:*mm* (the minute is derived from the name), no e-mail |
| `/usr/local/share/.acme.sh` | Two log files | `nas-certificate-runs.log` - one line per run with time and exit code; `nas-certificate-last-run.log` - what the last run printed |

The task's script runs the certificate program's daily check (`acme.sh --cron`) and records
the result. On most days the check finds nothing due. A certificate is renewed when Let's
Encrypt says it is time - roughly when a third of its life is left - and handed to DSM by
the hook.

The previous default certificate stays in DSM, unused.

## What the wizard sets at Cloudflare

| What | Value |
|------|-------|
| One DNS record | Type A, your home name, content: the NAS's address at home, proxy off (DNS only), TTL automatic, a comment that starts with "NAS Certificate" |
| During each issuance | A TXT record `_acme-challenge.<home name>`, created and removed by the NAS within a minute or two |

The API token is created by you. The permission it needs is *Zone - DNS - Edit* for the one
domain.
