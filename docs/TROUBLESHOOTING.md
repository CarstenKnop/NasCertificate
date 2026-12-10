# Troubleshooting

Every problem message in the wizard says what was found and what to do. This page collects
them by step, with a little more background. After changing something, press **Retry** on
the step - or **Check again**, which works on any step at any time.

- [The log](#the-log)
- [Step 1 - Connect](#step-1---connect)
- [Step 2 - Home name](#step-2---home-name)
- [Step 3 - DNS record](#step-3---dns-record)
- [Step 4 - Prepare the NAS](#step-4---prepare-the-nas)
- [Step 5 - Get the certificate](#step-5---get-the-certificate)
- [Step 6 - Install in DSM](#step-6---install-in-dsm)
- [Step 7 - Renewal](#step-7---renewal)
- [Step 8 - Finish](#step-8---finish)
- [Later on](#later-on)

## The log

**Diagnostic log** at the bottom of the window shows what the wizard did; **Open the log
folder** opens `%LOCALAPPDATA%\NasCertificate\logs`, where the same lines are kept for two
weeks, one file per day.

The log names every request and its result, and everything the NAS reported. It contains no
password, no token and no key: the exact secrets in use are removed from every line, and so
is anything that merely looks like one. It does contain your home name and the address of
your NAS - replace those before you post an excerpt anywhere.

## Step 1 - Connect

**"This PC cannot find ..."** - the name you typed does not resolve. Use the IP address of
the NAS instead; DSM shows it under *Control Panel, Network, Network Interface*.

**"... is not an address on a home network"** - the address is a public one. The wizard is
for a NAS at home and refuses to publish a public address under your name.

**"That is DSM's unencrypted address"** - you typed port 5000 or `http://`. Use the HTTPS
port, 5001 unless you changed it.

**Nothing answers** - check that the NAS is on, that the port is right, and that DSM's
firewall (*Control Panel, Security, Firewall*) lets this PC in.

**"The NAS presents a different certificate than last time"** - the wizard remembered the
certificate from the first contact and now sees another one. If you or DSM replaced the
certificate, choose **Trust this certificate**. If you cannot explain the change, stop: the
password would go to whatever answers at that address.

**The name or the password is wrong / the account is disabled / this address is blocked** -
DSM's own answers. After several wrong attempts DSM blocks the address of this PC for a
while (*Control Panel, Security, Protection*).

**A six-digit code is required / wrong** - type the current code from your authenticator
app. Codes are valid for half a minute; make sure the phone's clock is right.

**"... is not an administrator of the NAS"** - the account signed in but may not change
certificates. Use an account from the *administrators* group.

**"This NAS runs DSM 6"** - the wizard needs DSM 7.

## Step 2 - Home name

**"Public DNS knows no domain that ... could belong to"** - a typing mistake in the domain,
or a domain that is not registered.

**"The DNS of ... is not at Cloudflare"** - the wizard proves the name through Cloudflare's
DNS. A domain whose name servers are elsewhere cannot be used. Moving a domain's DNS to
Cloudflare is free and does not move the registration.

**"... is the domain itself"** - choose a name below the domain, such as
`nas-lan.example.com`.

**"... is already in use"** - public DNS answers for this name with something that is not
your NAS at home: a website, a tunnel, Cloudflare's proxy. The wizard never changes a name
that is in use. Choose another name; if you reach the NAS from outside as
`nas.example.com`, call the home name `nas-lan.example.com`.

**"... has CAA records ... and Let's Encrypt is not on it"** - your domain restricts which
authorities may issue certificates. Add a CAA record with the tag `issue` and the value
`letsencrypt.org` at Cloudflare (*DNS, Records*), then retry.

## Step 3 - DNS record

**"That does not look like a Cloudflare API token"** - paste the token itself: about forty
letters, digits, dashes and underscores. The *Global API Key* is refused on purpose - it can
do everything in your account.

**"Cloudflare does not accept this token"** - it was copied incompletely, has expired or was
deleted. Create a new one.

**The wizard asks for the Zone ID** - the token may edit records but not list your domains.
The Zone ID is on the domain's *Overview* page in the Cloudflare dashboard, at the bottom
right; **Open the domain's overview page** takes you to the dashboard.

**"That Zone ID belongs to ..."** - the ID of another domain was pasted.

**"The token cannot manage DNS records of this domain"** - the token lacks *Zone - DNS -
Edit* for this domain. Create it again and pick the right domain where the form asks which zones the token is for.

**"... already has a record at Cloudflare that this wizard did not create"** - the name is
taken at Cloudflare, even if it did not show in public DNS. The record is left untouched. Go
back to step 2 and choose another name. (If the record is one you made by hand for exactly
this purpose, delete it yourself and retry - the wizard only manages records it created.)

**"The record exists at Cloudflare, but public DNS does not answer ... yet"** - usually a
matter of seconds; wait a minute and retry.

## Step 4 - Prepare the NAS

**"DSM did not let the wizard switch on SSH"** - switch it on by hand: DSM, *Control Panel,
Terminal & SNMP, Enable SSH service*. Retry. The wizard then leaves it on at the end and
reminds you.

**"No SSH service answered" / the connection is refused** - DSM's firewall may block the SSH
port for this PC, or SSH runs on another port (the wizard reads the port from DSM).

**"The NAS identifies itself with another key than last time"** - the SSH host key changed
since the wizard last connected. After a DSM reinstallation that is expected: delete
`SshHostKey` from `settings.json` (see [Configuration](CONFIGURATION.md)) and retry. If you
cannot explain it, stop.

**The account cannot become root** - only members of the *administrators* group may use
`sudo` on DSM. The password for `sudo` is the account's own.

**"The NAS lacks a tool the set-up needs"** - unusual on DSM 7; update DSM.

**"The NAS cannot reach Let's Encrypt / Cloudflare / GitHub"** - the NAS needs outgoing
internet access. Check gateway and DNS server under *Control Panel, Network, General*, and
any rule in your router that keeps the NAS from going out.

**"The NAS cannot reach its own DSM in a way that works for renewals"** - DSM redirects its
unencrypted port to HTTPS, and the NAS cannot look up its own home name. Either remove the
tick at *Automatically redirect HTTP connection to HTTPS for DSM desktop* (*Control Panel,
Login Portal, DSM*) - the unencrypted port is then used by the NAS to talk to itself only -
or make sure the DNS server the NAS uses answers for your home name.

**The download or the installation failed** - retry. The log shows what the NAS said.

## Step 5 - Get the certificate

**"Paste the Cloudflare API token again"** - the wizard was closed between step 3 and step
5. The token is never saved on this PC, so it has to be pasted once more.

**"Cloudflare refused the token"** - seen from the NAS this time. The token was deleted or
does not cover this domain. Paste a working one.

**"Let's Encrypt is asking for a pause"** - a rate limit: too many certificates for this
name or too many failed attempts. Wait as long as the message says; repeated retries make
it longer.

**"... a matter of timing"** - Let's Encrypt looked before the proof had spread through
Cloudflare's DNS. Retry.

**"CAA record that does not allow Let's Encrypt"** - see step 2.

**"The NAS could not reach Let's Encrypt" / "could not look up an internet address"** - see
step 4; the connection was lost in between.

## Step 6 - Install in DSM

**"The NAS could not sign in to its own DSM"** - the hand-over uses a temporary
administrator account. It fails when the administrators group is restricted in an unusual
way, or when DSM enforces two-factor sign-in for *all* administrators with no exception for
local requests. Retry once; if it persists the log has DSM's answer.

**"The NAS did not trust the certificate"** - happens only when DSM is reached over HTTPS
and presents a certificate that does not match. Run step 4 again.

**"DSM did not let the wizard make the certificate the default"** - do it by hand: DSM,
*Control Panel, Security, Certificate*, select *NAS Certificate - <your name>*, *Action,
Edit*, tick *Set as default certificate*. Then press **Retry**.

**"DSM did not let the wizard move these services"** - a warning, not a failure. Assign them
under *Control Panel, Security, Certificate, Settings*.

**"DSM still presents another certificate"** - DSM's web server had not restarted yet, or
DSM's own interface is assigned to another certificate under *Settings* on that page. Give
it a minute and retry.

## Step 7 - Renewal

**"DSM did not let the wizard create the scheduled task"** - both of DSM's doors refused.
The page shows the task to create by hand: *Control Panel, Task Scheduler, Create,
Scheduled Task, User-defined script*, user `root`, daily, with the script from **Copy the
script**. Then press **Continue**.

**"A task called ... exists but runs as ..."** - it must run as root. Delete it and retry;
the wizard creates it correctly.

**"The task ... is switched off"** - tick it in the Task Scheduler and retry.

**"DSM started the task, but it did not report back"** - look at *Task Scheduler, Action,
View Result*, then retry.

**"The renewal check ended with an error"** - the lines above the message are what the
certificate program said. The most common causes are the ones from steps 5 and 6: a token
that no longer works, or DSM not being reachable for the hand-over.

**A real renewal fails with a rate limit** - Let's Encrypt issues only a handful of
identical certificates per week. The existing certificate stays valid; nothing is broken.

## Step 8 - Finish

**"SSH on the NAS is still switched on"** - the wizard could not switch it off. Do it by
hand: DSM, *Control Panel, Terminal & SNMP*, remove the tick at *Enable SSH service*.

**"... this PC cannot look up ..."** - everything on the NAS is done and the record exists,
but something between this PC and the internet removes private addresses from DNS answers.
Routers call this *DNS rebind protection*; some DNS filters do the same. Add an exception
for your domain there. On a FRITZ!Box it is under *Home Network, Network, Network Settings,
DNS Rebind Protection*; other routers have a similar list. Then press **Retry**.

**"... this PC gets ... instead of ..."** - a local DNS entry or the `hosts` file overrides
the name. Remove it.

**"This PC could not connect to https://..."** - the name resolves but nothing answers on
the port; check DSM's firewall.

**"... this PC does not trust what it presents"** - DSM presents another certificate at this
name. Run step 6 again.

## Later on

**The browser warning is back after some months** - a renewal failed. Run the wizard; step
7 starts the renewal check and shows what the NAS reports. Usually the token was deleted at
Cloudflare - create a new one, paste it in step 3, and step 5 stores it on the NAS.

**After a DSM update** - the certificate program lives in a folder DSM updates leave alone,
and the task is part of DSM's own scheduler. Nothing needs to be done. Run the wizard if
you want to be sure.

**The NAS got a new address** - run the wizard; it updates its own DNS record.

**Another device at home cannot open the name** - the device uses a DNS server that does not
return private addresses (see step 8), or it is on a guest network that cannot reach the
NAS.
