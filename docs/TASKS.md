# Tasks

Status of the work. `[x]` done, `[ ]` open.

## Research and design

- [x] Challenge types, lifetimes, limits and CAA at Let's Encrypt
- [x] `acme.sh`: installation on Synology, Cloudflare plug-in, Synology deploy hook
- [x] Cloudflare API: tokens, permissions, zones, DNS records, DNS over HTTPS
- [x] DSM Web API: sign-in, terminal, certificates, task scheduler
- [x] Decision on where the certificate work runs
- [x] Specification and plan

## Core

- [x] Log seam with redaction; secret registry
- [x] NAS address and home name rules
- [x] TLS probe and trust on first use
- [x] DNS lookups, zone finder, CAA check, wildcard detection
- [x] Cloudflare DNS client
- [x] DSM client
- [x] Shell scripts and their answers
- [x] SSH shell
- [x] Wizard engine, session, settings
- [x] Step 1 - Connect to the NAS
- [x] Step 2 - Choose the home name
- [x] Step 3 - Create the DNS record
- [x] Step 4 - Prepare the NAS
- [x] Step 5 - Get the certificate
- [x] Step 6 - Install it in DSM
- [x] Step 7 - Schedule the renewal
- [x] Step 8 - Finish and verify
- [x] Undo guide

## Desktop

- [x] Composition root, logging, platform services
- [x] Main window, step rail, diagram
- [x] Input views for the steps that ask for something
- [x] Showcase mode

## Tests

- [x] Rules, parsers, clients
- [x] Engine and settings
- [x] Every step: already done, normal path, failures
- [x] Repository guard

## Documentation

- [x] README, user guide, troubleshooting
- [x] Security, configuration, architecture, tech sheet
- [x] Changelog

## Ideas for later

- [ ] More than one name per certificate
- [ ] An "undo everything" button that performs the undo guide
- [ ] ECDSA keys as an option
