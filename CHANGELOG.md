# Changelog

All notable changes to this project are recorded here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.0.0] - 2026-12-10

First version.

### Added

- A wizard of eight steps that gives a Synology NAS a trusted Let's Encrypt certificate at a
  home-only name, without opening a port:
  1. **Connect to the NAS** - address check, trust on first use for the certificate DSM
     presents, sign-in with optional six-digit code, administrator and DSM 7 check.
  2. **Choose the home name** - zone at Cloudflare, name not in use, wildcard detection,
     CAA check; the list of changes and an explicit start.
  3. **Create the DNS record** - API token check, one A record, DNS only, pointing at the
     NAS's private address; waits until public DNS shows it.
  4. **Prepare the NAS** - SSH on if needed, root shell, tools and reachability, the way to
     the NAS's own DSM, installation of acme.sh.
  5. **Get the certificate** - issuance on the NAS with DNS-01 through Cloudflare.
  6. **Install it in DSM** - hand-over by acme.sh's Synology hook with a temporary
     administrator, default certificate, services moved, check of what DSM presents.
  7. **Schedule the renewal** - a daily root task in DSM's Task Scheduler, a test run, and
     an optional real renewal as proof.
  8. **Finish and verify** - SSH off again, lookup and trusted connection from this PC,
     sign-out; the list of changes and the undo guide.
- Every step checks before it changes and reads back afterwards, so the wizard can be
  stopped, closed and run again; a second run is a health check that changes nothing.
- A name that already has an address record the wizard did not create is refused, and that
  record is never changed or deleted.
- Fall-backs where DSM refuses a change through its API: DSM's own command-line tool, then
  instructions for doing it by hand.
- Removal of secrets from everything logged or shown: the exact secrets in use, and anything
  shaped like one.
- A showcase mode that presents the window with invented data, for screenshots.
- Documentation: README, user guide, troubleshooting, security, configuration,
  architecture, tech sheet, research, specification, plan and tasks.
- A test suite of more than 750 tests that runs offline, including complete runs through
  all eight steps and a guard that keeps credentials, private addresses, e-mail addresses
  and personal paths out of the source tree.

### Changed during the first run against a real NAS

- The instructions for creating the API token follow Cloudflare's current token page, where
  the domain is chosen in place of "All zones".
- The installer of the certificate program is handed to the shell instead of being started
  directly: DSM does not allow programs to be started from its temporary folder.
