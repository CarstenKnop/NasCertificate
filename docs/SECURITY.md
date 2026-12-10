# Security

What the set-up exposes, which secrets the wizard handles, where anything is kept, and what
all of this does not protect against.

- [What the result exposes](#what-the-result-exposes)
- [Secrets the wizard handles](#secrets-the-wizard-handles)
- [Who the password is sent to](#who-the-password-is-sent-to)
- [What is stored where](#what-is-stored-where)
- [The log](#the-log)
- [What the application may open and contact](#what-the-application-may-open-and-contact)
- [Changes to the NAS and to Cloudflare](#changes-to-the-nas-and-to-cloudflare)
- [The source tree](#the-source-tree)
- [What this does not protect against](#what-this-does-not-protect-against)
- [Revoking access](#revoking-access)

## What the result exposes

Nothing becomes reachable that was not reachable before. No port is opened, no forwarding
is set up, and the NAS only makes outgoing connections: to Let's Encrypt, to Cloudflare's
API, and once to GitHub for the certificate program.

Three things become **publicly known**:

- **The name** you chose exists in public DNS.
- **The private address** it points to (for example an address starting with 192.168) is
  visible to anyone who looks the name up. A private address cannot be reached from the
  internet; it tells an outsider how your home network is numbered and nothing more.
- **The certificate** is listed in the public certificate transparency logs, with the name
  and the dates. Every publicly trusted certificate is.

If the name itself gives something away, choose a plainer one.

## Secrets the wizard handles

| Secret | Typed where | Kept where | Until when |
|--------|-------------|------------|------------|
| DSM password | In the wizard, by you | In memory | The last step, or closing the window |
| Six-digit code | In the wizard, by you | In memory | The sign-in it was typed for |
| Cloudflare API token | In the wizard, by you | In memory, then on the NAS | On this PC: until the NAS has it. On the NAS: until you remove it |
| DSM session | Issued by DSM | In memory | Sign-out in the last step |

- Secrets are typed or pasted by you. The wizard never reads one from a file, the clipboard
  or the environment.
- The password is used for three things: the sign-in to DSM, the SSH login, and `sudo`. For
  `sudo` it is written to the input of the command, never onto a command line. For creating
  the scheduled task DSM asks to have it confirmed once more.
- The token travels to the NAS inside a script that is written to the input of a root shell
  over SSH. It never appears on a command line, in a process list or in a temporary file on
  this PC.
- **No DSM password is stored anywhere - not on this PC and not on the NAS.** When the NAS
  hands a certificate to DSM, now and at every renewal, the certificate program creates a
  temporary administrator account, signs in with it and deletes it again. This needs root on
  the NAS, which the scheduled task has.

### The token on the NAS

The one secret that stays is the Cloudflare token, in the configuration of the certificate
program under `/usr/local/share/.acme.sh`, in a folder and a file only root can read.
Renewals need it there; without it nothing could renew by itself.

What it is worth to someone who obtains it: it can edit the DNS records of the one domain
you picked. That is enough to redirect names of that domain or to obtain certificates for
them, so it deserves care - but it cannot touch other domains, your Cloudflare account, or
anything on the NAS. Someone who can read the file is already root on your NAS.

Keep the token narrow - *Zone - DNS - Edit* for the one domain, as the wizard's
instructions say - and delete it at Cloudflare if you ever stop using the set-up.

## Who the password is sent to

DSM out of the box presents a certificate it made for itself, which cannot be verified. The
wizard therefore works the way SSH does:

- On **first contact** it records the fingerprint (SHA-256) of the certificate and tells
  you so. It cannot know whether that first contact is genuine - nobody can - but your NAS
  is on your own network and you typed its address.
- From then on the password is sent only to a server that presents **the same certificate**.
  If it differs, the wizard stops before sending anything and asks.
- After the set-up, a certificate that Windows trusts **and** that is valid for your home
  name is accepted too - that is the new certificate, and its renewals.

The SSH connection is treated the same way: the host key is remembered on the first
connection, and a different key later stops the wizard.

The connection to Cloudflare and to public DNS uses ordinary certificate validation.

## What is stored where

**On this PC**, under `%LOCALAPPDATA%\NasCertificate`:

- `settings.json` - the address of the NAS, the administrator's *name*, the home name,
  Cloudflare's Zone ID, the remembered fingerprints, the name of DSM's previous default
  certificate, and whether the wizard still has to switch SSH off. No password, no token.
- `logs\` - the diagnostic log, see below.

**On the NAS:**

- `/usr/local/share/.acme.sh` - the certificate program, its configuration with the token,
  the certificate and its private key, and two small log files of the renewal task.
- DSM's certificate store - the certificate and its key, as for any certificate in DSM.
- One entry in DSM's Task Scheduler.

**At Cloudflare:** one DNS record, and the token you created.

## The log

Every line that is logged or shown passes two filters:

1. **The exact secrets in use** - the password, the code, the token, DSM's session
   identifiers - are removed wherever they appear, whatever surrounds them.
2. **Anything shaped like a secret** is removed as well: private key blocks, bearer tokens,
   JSON Web Tokens, `name=value` pairs whose name means password, token, key or secret, and
   long unbroken runs of letters and digits.

The token is identified in the log by a short fingerprint that cannot be turned back into
the token.

Certificate bodies the NAS prints are not shown. What the log does contain: your home name,
the address of the NAS, the account name, and what DSM, Cloudflare and the certificate
program answered. Tests check that a complete run leaves no password and no token in the
log, in the settings or on screen.

## What the application may open and contact

The application **opens the browser** for two kinds of address only: pages on
`dash.cloudflare.com`, and your home name. Anything else is refused and logged.

It **contacts**:

- your NAS - DSM's Web API over HTTPS, and SSH;
- `api.cloudflare.com` - with your token, for the zone and the one record;
- `cloudflare-dns.com` - public DNS lookups over HTTPS for the name check;
- this PC's own DNS - to look up the NAS and, at the end, the home name.

There is no telemetry, no update check and no other destination. A proxy configured in
Windows is not used for the connection to the NAS.

## Changes to the NAS and to Cloudflare

- Nothing is changed before you have seen the list of changes for the exact name and
  pressed **Start the setup**.
- At Cloudflare the wizard creates one record and may later update **that** record. A record
  it did not create is never changed or deleted; a name that has one is refused. The record
  is created with the proxy off and marked with a comment, which is how it is recognised.
- Only private addresses are published.
- SSH is switched on only if it was off, and switched off again by the last step. The
  obligation is written to `settings.json` before SSH is switched on, so a wizard that is
  closed half-way still knows - it tries on the way out, and the next run finishes the job.
- The certificate program is a pinned release, downloaded from its GitHub release address
  over HTTPS by the NAS, into its own folder. Nothing is piped from the internet into a
  shell.
- The scripts the wizard runs as root are built from fixed text. The values that go into
  them - the name, the token, the Zone ID - are checked against strict patterns first, so
  nothing typed into the wizard can become a command.
- The scheduled command never disables certificate checking.
- DSM's previous certificate is kept, and its name remembered for the undo guide.

## The source tree

The repository contains no credentials and no configuration file that could hold any. A
test reads every text file in the tree and fails on token shapes, addresses of private
networks, e-mail addresses, paths into a user profile and network share paths. Examples and
tests use `example.com` and the address ranges reserved for documentation; private addresses
needed by tests are assembled at run time. Screenshots come from the showcase mode, which
contacts nothing and shows invented data only.

## What this does not protect against

- **Someone with root on the NAS** can read the token and the certificate's private key.
- **A first contact that was already intercepted.** The fingerprint check protects every
  later connection, not the very first one.
- **Malware on this PC** while you type the password.
- **A compromised Cloudflare account.** Whoever controls your DNS controls your names.
- **Devices on your home network.** The certificate proves to your browser that it is
  talking to your NAS; it does not decide who may sign in. DSM's own protections - strong
  passwords, two-factor sign-in, auto block - matter as before.

## Revoking access

- **Token:** Cloudflare dashboard, *My Profile, API Tokens*, delete it. It stops working at
  once, wherever a copy may be. Renewals then fail until a new token is stored (run the
  wizard, paste the new token in step 3).
- **Certificate:** it expires by itself. To stop using it, make another certificate the
  default in DSM.
- **Everything:** the undo guide on the wizard's last page, also in the
  [user guide](USER-GUIDE.md#undoing-everything).
