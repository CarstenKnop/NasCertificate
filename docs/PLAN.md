# Plan

How the specification is turned into a working application, and in which order.

---

## 1. Shape of the solution

```
NasCertificate.slnx
├── src/NasCertificate.Core      no UI; everything that can be tested without a window
│   ├── Abstractions             log, clock, browser seams
│   ├── Security                 Redactor, SecretRegistry
│   ├── Net                      NAS address, TLS probe, trust on first use
│   ├── Cloudflare               home name rules, public DNS lookups, DNS API client
│   ├── Dsm                      DSM Web API client
│   ├── Nas                      SSH shell, the scripts, what they report, acme.sh output
│   └── Wizard                   engine, session, settings, the eight steps
├── src/NasCertificate.App       WPF: composition root, view models, views, showcase
└── tests/NasCertificate.Core.Tests
```

The structure, the step contract, the engine and the look are those of the sibling
application HA Remote Access, so that both feel and read the same.

## 2. Decisions

| Question | Decision | Why |
|---|---|---|
| Where the certificate work runs | On the NAS: `acme.sh`, Cloudflare DNS plug-in, Synology deploy hook with a temporary administrator, DSM Task Scheduler | Renewal must not depend on a PC; no DSM password has to be stored |
| How the application reaches the NAS | DSM Web API for everything DSM offers; SSH for the root shell | The API cannot install software; SSH alone cannot switch itself on |
| Trust in the first connection | Fingerprint remembered on first use | The NAS starts with a certificate nothing can validate |
| Token permission | Zone - DNS - Edit for the one zone | The least that can create one record and answer DNS challenges |
| Key type | RSA 2048 | Works with every DSM version and every client |
| Renewal schedule | Daily check at a quiet hour; the authority decides when to renew (ARI) | Lifetimes are shrinking to 45 days; a fixed interval would age badly |
| How the deploy hook reaches DSM | `http://localhost` when DSM answers there, otherwise HTTPS under the home name | A scheduled run cannot skip certificate checks |
| Ownership of the DNS record | A comment on the record | Free plans support it; it survives renames of the application |

## 3. Order of work

1. **Research** - primary sources for ACME, `acme.sh`, Cloudflare and the DSM API.
   Result: [RESEARCH.md](RESEARCH.md).
2. **Specification** - [SPECIFICATION.md](SPECIFICATION.md).
3. **Core, bottom up**
   1. Seams, redaction, secret registry.
   2. Address and name rules, TLS probe, trust.
   3. Cloudflare: DNS over HTTPS, zone finder, CAA check, API client.
   4. DSM client: discovery, sign-in, terminal, certificates, tasks.
   5. NAS: scripts, shell contract, SSH implementation, state parsing, output cleaning.
   6. Wizard: session, settings, engine, the shared NAS access, eight steps, undo guide.
4. **Tests** alongside each part, with hand-written fakes for HTTP, DNS, DSM, the shell,
   the clock and the TLS probe.
5. **Desktop** - composition root, view models, views, showcase scenes.
6. **Build clean, tests green.**
7. **Documentation** - README with showcase screenshots, user guide, troubleshooting,
   security, configuration, architecture, tech sheet, changelog.
8. **Live run** against a real NAS, reading the log and fixing what it shows.

## 4. Risks and how they are met

| Risk | Answer |
|---|---|
| DSM answers "no permission" to a change made through the API | Second route through the root shell (`synowebapi`), third route: clear instructions |
| The token may not list zones | Ask for the Zone ID, with a button that opens the right page |
| The name is already in use | Checked twice: in public DNS before approval, through the API before creating |
| A wildcard record makes every name look taken | A random sibling name is asked for; the same answer means wildcard, and the API check decides |
| DSM redirects HTTP to HTTPS | Deploy under the home name; skip the certificate check once, for the first deployment only |
| A deployment is interrupted | The leftover temporary administrator is detected and removed |
| The web server restarts when the default certificate changes | Calls after the change are retried; the proof is a fresh TLS connection |
| The router filters private addresses from DNS answers | The last step asks this PC's own resolver and explains the fix |
| A secret ends up in a message from a server | Exact-value scrubbing in front of every sink, pattern masking behind it |
| The application is closed while SSH is on | Switch-off on exit, and a remembered flag for the next start |

## 5. Verification

- Unit tests for every rule and every parser; step tests for "already done", the normal
  path and each failure.
- A repository guard test: no tokens, private addresses, profile paths, shares or e-mail
  addresses in any text file.
- Showcase mode for every screen.
- The live run, judged by the acceptance list in the specification.
