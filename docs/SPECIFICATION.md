# Specification

What NAS Certificate does, for whom, and what "finished" means. The reasons behind the
technical choices are in [RESEARCH.md](RESEARCH.md); how it is built is in
[ARCHITECTURE.md](ARCHITECTURE.md).

Examples use `nas-lan.example.com` as the home name and `192.0.2.10` as a stand-in for the
address of the NAS on the home network.

---

## 1. Purpose

A Windows wizard that gives a Synology NAS a certificate browsers trust, for use **at home
only**:

- DSM opens at `https://nas-lan.example.com:5001` without a warning.
- The name is a DNS-only record at Cloudflare that points at the NAS's home address.
  Nothing is opened to the internet: no port forwarding, no tunnel, no proxy.
- The certificate is a free one from Let's Encrypt, proven through a DNS challenge.
- The NAS renews it by itself.

The application does the work. The person types four things and presses one approval.

## 2. Who it is for

Somebody who owns a domain whose DNS is at Cloudflare, has a Synology NAS with DSM 7, and
is comfortable signing in to both - but does not want to learn ACME clients, shell scripts
or the DSM task scheduler.

## 3. What is out of scope

- Making the NAS reachable from the internet. (A name that is already public - for example
  one behind Cloudflare's proxy - is never touched.)
- DNS providers other than Cloudflare; certificate authorities other than Let's Encrypt.
- DSM 6 and older.
- Wildcard certificates and more than one name per NAS.
- Certificates for other devices.

## 4. What the person provides

| Input | Where | Kept? |
|---|---|---|
| Address of the NAS at home | Step 1 | In the settings file |
| DSM administrator name | Step 1 | In the settings file |
| DSM password | Step 1, typed by the person | In memory until the last step, never written anywhere |
| Six-digit code | Step 1, only when DSM asks for one | Used once |
| Home name | Step 2 | In the settings file |
| "Start the setup" | Step 2, after reading what will change | The approved name is remembered |
| Cloudflare API token | Step 3, pasted by the person | In memory until the NAS has stored it; on the NAS in a file only root can read |
| Cloudflare Zone ID | Step 3, only when the token may not look the domain up by name | In the settings file |

## 5. The eight steps

Every step follows the same contract: **check first, change second, verify after.** A step
whose outcome already holds reports "already done" and changes nothing, so the wizard can
be run again at any time.

| # | Step | Checks | Changes | Verifies |
|---|---|---|---|---|
| 1 | **Connect to the NAS** | Address is on the home network; the certificate DSM presents; the sign-in; administrator rights; DSM 7 | Nothing on the NAS. Remembers the certificate's fingerprint on this PC | Model and version read back |
| 2 | **Choose the home name** | Name is well-formed; its domain is at Cloudflare; the name is not in use; no CAA record forbids Let's Encrypt | Nothing | Shows what will change and waits for "Start the setup" |
| 3 | **Create the DNS record** | Token is accepted; the zone; every record that already has this name | Creates one A record: DNS only, pointing at the NAS | Public DNS answers with the NAS's address |
| 4 | **Prepare the NAS** | SSH state; root rights; tools; the NAS reaches Let's Encrypt and Cloudflare; how the NAS reaches its own DSM | Switches SSH on if it was off; installs `acme.sh` if missing; removes a leftover temporary account | Installed version read back |
| 5 | **Get the certificate** | Whether a valid Let's Encrypt certificate is already there | Stores the token on the NAS; requests the certificate | Certificate file is valid and from Let's Encrypt |
| 6 | **Install it in DSM** | DSM's certificate list; which one is the default | Imports the certificate; makes it the default; moves the services of the previous default | A TLS connection from this PC sees exactly this certificate |
| 7 | **Schedule the renewal** | DSM's task list | Creates the daily task | Runs the task once and reads its result |
| 8 | **Finish and verify** | - | Switches SSH off if the wizard switched it on; signs out; forgets the password | This PC resolves the name to the NAS and gets a trusted certificate there |

## 6. Requirements

### 6.1 Safety

- **S1** The wizard never changes or deletes a DNS record it did not create. A name that
  already has an address record the wizard did not create is refused - even one that points
  at this NAS - and the person is asked for another name.
- **S2** The wizard publishes private addresses only. A NAS address outside the private
  ranges is refused.
- **S3** The record is created with the proxy switched off and marked with a comment, which
  is how the wizard recognises it later.
- **S4** Nothing is changed before the person has read the list of changes for this exact
  name and pressed "Start the setup". Approval for one name does not carry over to another.
- **S5** SSH is switched on only when it was off, and switched off again by the last step.
  If the application is closed in between, it tries to switch SSH off on the way out and
  remembers that it still has to.
- **S6** The password is sent only to a server that presents the certificate remembered on
  first contact, or a certificate this PC trusts for the home name.
- **S7** The scheduled command never disables certificate checking.
- **S8** Every change is recorded with the way to reverse it by hand, and the last step
  shows the complete undo guide.

### 6.2 Secrets

- **K1** Passwords, tokens and codes are typed or pasted by the person into the
  application. They are never read from files, the clipboard or the environment.
- **K2** No secret is written to the log, the settings file or anywhere else on this PC.
- **K3** Every log line and every line shown in the window passes two filters: the exact
  secrets in use are removed, then anything shaped like a secret.
- **K4** Scripts that carry the token reach the NAS as input to a shell over SSH, never as
  part of a command line.
- **K5** The only place the token is stored is the configuration of the certificate client
  on the NAS, readable by root only. No DSM password is stored anywhere: renewals sign in
  with an account that exists for one request.

### 6.3 Robustness

- **R1** Each step can be retried; a retry starts with the checks again.
- **R2** When DSM refuses a change through its API, the wizard tries the same change
  through DSM's own command-line tool, and failing that explains what to click.
- **R3** Error messages say what happened, why it probably happened and what to do next,
  in words that do not assume the reader knows ACME.
- **R4** Long operations show what is happening, line by line.

### 6.4 Quality

- **Q1** C# on .NET 10, WPF, MVVM. Logic lives in a library without any reference to the
  desktop; the window only binds.
- **Q2** The solution builds without warnings; the tests run with a plain `dotnet test`,
  without a NAS, a Cloudflare account or a network.
- **Q3** A showcase mode renders every screen from made-up data, so screenshots never
  contain anything real.
- **Q4** The repository contains no host names, addresses, accounts or paths of a real
  installation; a test fails the build if one slips in.

## 7. Acceptance

The work is finished when:

1. the solution builds without warnings and every test passes;
2. the wizard has completed all eight steps against a real NAS;
3. `https://<home name>:5001` opens DSM from this PC with a trusted certificate;
4. the renewal task exists and a test run of it succeeded;
5. the log of that run contains no token, password or key material;
6. README, user guide, troubleshooting, security and configuration documents are complete,
   including the limits and how to undo everything.

## 8. Known limits

- The home name resolves only where DNS answers with private addresses. Some routers
  filter those ("DNS rebind protection"); the last step detects this and explains the
  exception to add.
- Away from home the name leads nowhere. That is the intention.
- The certificate and the fact that the name exists are public: certificates are listed in
  public transparency logs, and the DNS record is visible to anyone who asks for it. The
  address it reveals is a private one.
- A major DSM update may remove software that is not a package. The wizard can simply be
  run again; it repairs what is missing.
