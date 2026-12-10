# Research

What was checked before anything was designed, where it was checked, and what it means for
the application. Everything here was read from the primary source in December 2026.

---

## 1. The goal

A Synology NAS at home opens its web interface (DSM) over HTTPS on port 5001. Out of the box
it presents a certificate it signed itself, so every browser shows a warning and some refuse
the page altogether. The goal is a certificate browsers trust, without opening anything to
the internet:

```
 browser at home ──HTTPS──► https://nas-lan.example.com:5001 ──► the NAS, on its home address
                            (the name exists in public DNS,
                             its address works only at home)
```

Three things are needed:

1. **A name on a domain you own**, pointing at the home address of the NAS. A certificate
   authority issues certificates for names, not for private addresses or names like
   `nas.local`.
2. **A certificate for that name** from Let's Encrypt, which is free.
3. **Renewal without anybody doing anything**, because these certificates are short-lived.

The question for the research was: **which route does this with the fewest inputs and the
fewest things that can silently break?**

---

## 2. Proving the name: why DNS-01

Let's Encrypt issues a certificate when you prove that you control the name. Source:
<https://letsencrypt.org/docs/challenge-types/>.

| Challenge | How it works | Usable here? |
|---|---|---|
| HTTP-01 | Let's Encrypt fetches a file from port 80 of the name | No - the name points to a private address; nothing can be reached from outside |
| TLS-ALPN-01 | Same, on port 443 | No, same reason |
| DNS-01 | A TXT record at `_acme-challenge.<name>` holds the proof | **Yes** - "You can use this challenge to validate domain names whose webservers aren't exposed to the public internet." |

DSM's built-in Let's Encrypt support uses HTTP-01 and therefore needs ports 80 and 443
forwarded from the internet to the NAS. That is exactly what is not wanted. DNS-01 needs
only an API to the DNS provider - here Cloudflare.

An A record with a private address in public DNS is no obstacle: DNS-01 never looks at the
A record. Cloudflare has no restriction on DNS-only records with private content either;
restrictions (error 1002) apply only to *proxied* records
(<https://developers.cloudflare.com/dns/private-origins/troubleshooting/>).

**CAA records.** If the domain has CAA records, one of them must name `letsencrypt.org`
or issuance is refused. The nearest CAA record set from the name upward counts; no CAA
record at all means every authority may issue. Source: <https://letsencrypt.org/docs/caa/>.
The wizard checks this before anything is changed.

---

## 3. Where the certificate work runs

Two routes were compared.

| | **A. On the NAS** (`acme.sh` + scheduled task) | **B. On the PC** (ACME in the app + import through the DSM API + Windows scheduled task) |
|---|---|---|
| Renewal depends on | The NAS being on - it always is | The PC being on at the right time, every few weeks |
| DSM password stored | **No** - the deploy hook creates an administrator for one login and deletes it | **Yes**, on the PC, plus a way around two-factor sign-in |
| Cloudflare token stored | On the NAS, in a file only root can read | On the PC |
| Needs SSH on the NAS | Once, for the set-up; switched off again | No |
| Maturity | `acme.sh` is the de-facto standard client on Synology; it has its own Synology guide and deploy hook | Everything would be new code |

**Decision: route A.** Renewal belongs on the machine that needs the certificate; nothing
secret has to be kept on the PC at all; and no DSM password is stored anywhere. The price -
SSH switched on for a few minutes during the set-up - is paid once and undone by the wizard.

Let's Encrypt is shortening certificate lifetimes: 90 days today, 64 days from 10 February
2027, 45 days from 16 February 2028, and "renewing at a hardcoded interval of 60 days will
no longer be sufficient" (<https://letsencrypt.org/2025/12/02/from-90-to-45>). Expiry
e-mails ended on 4 June 2025. Both make a PC-bound renewal a poor fit.

---

## 4. acme.sh

Sources: the repository <https://github.com/acmesh-official/acme.sh> (script, `deploy/synology_dsm.sh`,
`dnsapi/dns_cf.sh`, release notes) and its wiki (Synology NAS Guide, dnsapi, Options and
Params, ARI).

| Fact | Value |
|---|---|
| Release installed by the wizard | 3.1.7 (19 November 2026), from `https://github.com/acmesh-official/acme.sh/archive/refs/tags/3.1.7.tar.gz` |
| Install command (guide) | `./acme.sh --install --nocron --home /usr/local/share/.acme.sh` |
| Default certificate authority | ZeroSSL - Let's Encrypt has to be chosen with `--server letsencrypt` |
| Account e-mail | Not needed for Let's Encrypt |
| Key type used | RSA 2048 (`--keylength 2048`): accepted by every DSM version; the certificate lives in `<home>/<name>/` |
| Renewal timing | ACME Renewal Information (ARI, RFC 9773) since 3.1.4, on by default: the authority says when to renew. No `--days` is passed. |
| Exit codes | `--issue`/`--renew`: 0 done, 2 not due yet. `--cron`: 0 when everything was renewed or skipped, non-zero when something failed |
| Refuses to run under `sudo` | Yes, unless the `SUDO_*` variables are absent or `--force` is given - the wizard's scripts run as real root with those variables removed |
| File protection | Configuration files are created with mode 600, the home folder with 700 |

**Scheduling.** The guide recommends DSM's Task Scheduler (user root, a user-defined script
running `acme.sh --cron --home ...`) and advises against a cron entry, because DSM's
Security Advisor flags unknown cron entries. The guide suggests weekly; with ARI and
shorter lifetimes the wizard schedules the check **daily**.

### The Cloudflare DNS plug-in (`dns_cf`)

- Variables: `CF_Token` and either `CF_Zone_ID` or `CF_Account_ID`.
- With `CF_Zone_ID` the plug-in calls only `GET zones/<id>` and the `dns_records`
  endpoints of that zone. Cloudflare accepts "DNS Write" for both, so **Zone - DNS - Edit
  for the one zone is enough**.
- With `CF_Zone_ID`, token and zone id are saved in the domain's own configuration file
  (`<home>/<name>/<name>.conf`), which only root can read.

### The Synology deploy hook (`synology_dsm`)

Read in full (file dated 7 November 2026).

- **Temporary administrator** (`SYNO_USE_TEMP_ADMIN=1`): must run as root on the NAS
  itself. It creates the user `sc-acmesh-tmp` with a random password, adds it to
  `administrators`, logs in once, imports the certificate, logs out and deletes the user.
  If two-factor sign-in is enforced for administrators it switches that enforcement off
  for the one login request and restores it immediately. A run that is killed half-way can
  leave the user behind - the wizard looks for it and removes it.
- **Which certificate is replaced** is decided by the description (`SYNO_CERTIFICATE`).
  With `SYNO_CREATE=1` a certificate with that description is created if there is none.
- **A newly created certificate is not made the default.** `as_default` is sent only when
  the certificate being replaced already is the default. So the wizard makes it the default
  once, through the DSM API; every later renewal keeps it.
- Settings are saved in the domain configuration and used again at every renewal.
- **`--insecure` is not remembered** (since 3.1.7): it "applies to the run it is given to
  only". This matters for how the hook reaches DSM:

| How the hook reaches DSM | Works at renewal? |
|---|---|
| `http://localhost:5000` (the hook's default) | Yes - unless DSM redirects HTTP to HTTPS |
| `https://localhost:5001` | Only with `--insecure`, which a scheduled renewal no longer has |
| `https://<home name>:5001` with `SYNO_LOCAL_HOSTNAME=1` | Yes - the certificate matches the name. Only the very first deployment, which still meets the old certificate, needs `--insecure` |

  The wizard therefore tests from the NAS itself whether `http://localhost:<port>` answers
  directly. If it does, that is used. If DSM redirects, the home name is used instead.
  Adding `--insecure` to the scheduled command is not an option: it would switch off
  certificate checking for Let's Encrypt and Cloudflare as well.

---

## 5. Cloudflare

Source: <https://developers.cloudflare.com/api/> and the fundamentals pages on tokens.

| Fact | Value |
|---|---|
| Token page | `https://dash.cloudflare.com/profile/api-tokens` |
| Template | "Edit zone DNS" contains exactly one permission: DNS Write (shown as Zone - DNS - Edit) |
| Pre-filled form | `...?permissionGroupKeys=[{"key":"dns","type":"edit"}]&accountId=*&zoneId=all&name=...` - documented; pre-fills the form only, the person still picks the one zone and creates the token |
| Token formats | Older: 40 URL-safe characters. Newer: prefix `cfut_` (user) or `cfat_` (account) + 40 characters + checksum. `cfk_` is the Global API Key and is refused by the wizard |
| Verify | `GET /user/tokens/verify` - user tokens only |
| Find a zone by name | `GET /zones?name=` - documented as needing Zone Read. Whether a DNS-only token is answered is not documented, so the wizard tries it and otherwise asks for the Zone ID |
| Read a zone by id | `GET /zones/<id>` - DNS Write is accepted |
| Records | `GET/POST /zones/<id>/dns_records`, `PATCH .../<record id>`; `name=` filters exactly; `proxied: false`; `ttl: 1` means automatic (300 s when not proxied) |
| Record comment | Available on the free plan, up to 100 characters - used to mark the record as the wizard's |
| Rate limit | 1200 requests per five minutes |

Lookups that need no token go to Cloudflare's DNS over HTTPS endpoint
(`https://cloudflare-dns.com/dns-query`, JSON). It supports NS, A, AAAA and CAA. A name
that does not exist below a Cloudflare zone is answered with status 0 and no answer
section, so "no answer" - not the status - means "no record".

---

## 6. The DSM Web API

Synology documents the sign-in (DSM Login Web API Guide); the rest is taken from
maintained open-source clients whose request shapes agree with each other.

- **Encoding.** Form-encoded POST to `/webapi/entry.cgi`. `SYNO.Core.*` parameters are JSON
  text: strings quoted, numbers and booleans bare, arrays and objects as one field.
- **Sign-in.** `SYNO.API.Auth` `login`, version 7 on DSM 7, with `enable_syno_token=yes`;
  credentials in the POST body. The session id travels as `_sid` and in the `id` cookie,
  the token in the `X-SYNO-TOKEN` header on every call. Error 403 means "a two-factor code
  is required", 404 "wrong code", 400 "wrong name or password", 407 "address blocked".
- **Administrator check.** Any administrator-only call answers 105 otherwise.

| Purpose | API | Notes |
|---|---|---|
| Model and version | `SYNO.DSM.Info` `getinfo` v2 | `model`, `version_string` |
| SSH switch | `SYNO.Core.Terminal` `get` / `set` v3 | `enable_ssh`, `ssh_port`; keys left out are kept |
| Certificates | `SYNO.Core.Certificate.CRT` `list` / `set` v1 | `set` with `id`, `desc`, `as_default=true` |
| Services of a certificate | `SYNO.Core.Certificate.Service` `set` v1 | `settings=[{service, old_id, id}]` |
| Password confirmation | `SYNO.Core.User.PasswordConfirm` `auth` v2 | returns `SynoConfirmPWToken`, needed for root tasks since DSM 7.2 |
| Tasks | `SYNO.Core.TaskScheduler` `list` v3, `get` v4, `run` v2 | |
| Root tasks | `SYNO.Core.TaskScheduler.Root` `create` / `set` v4 | `owner="root"`, `type="script"`, `schedule`, `extra.script` |

**Known uncertainty.** Some DSM builds are reported to answer 105 to changes made through
an API session that did not perform the web interface's own handshake. The wizard therefore
has a second way for each change: with root on the NAS it uses DSM's own `synowebapi`
command, and if that is refused too it shows what to do by hand.

---

## 7. Root on the NAS

- DSM lets members of `administrators` log in over SSH and use `sudo`; root itself cannot
  log in.
- SSH is off by default. It can be switched on and off through `SYNO.Core.Terminal`.
- A script is handed to `sudo -S /bin/sh -s` as input. Nothing secret appears on a command
  line, so nothing secret appears in the process list of the NAS.
- SSH.NET (MIT licence) provides the SSH connection, including input streams for commands.

---

## 8. This PC's side

- **Trusting the first connection.** The NAS's present certificate cannot be validated -
  that is the starting point. The wizard remembers its fingerprint on first contact and
  from then on accepts only that certificate, or one this PC trusts that was issued for the
  home name.
- **Name resolution.** Some routers remove private addresses from DNS answers ("DNS rebind
  protection"). The final check therefore asks this PC's own resolver and explains what to
  change if the address does not come back, instead of reporting success on the strength of
  a public lookup.
- **Let's Encrypt limits** that matter: 5 certificates per exact name per week, 5 failed
  validations per name per hour (<https://letsencrypt.org/docs/rate-limits/>). The wizard
  never asks for a certificate when a valid one is already there, and the optional "renew
  now" is a deliberate button.

---

## 9. What this means for the design

1. Four things are asked for: the NAS's address and an administrator sign-in, the home
   name, and a Cloudflare token. Everything else is found out.
2. The DNS record is created by the wizard from this PC; the certificate is requested by
   the NAS.
3. The wizard refuses a name that already has a record it did not create.
4. SSH is switched on only if it was off, and switched off again by the last step.
5. The proof at the end is a real TLS connection from this PC to the home name.
