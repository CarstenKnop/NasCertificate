# User guide

This guide walks through the wizard from the first start to a NAS that opens with a padlock,
and through what happens afterwards. It assumes nothing about certificates.

- [Before you start](#before-you-start)
- [The window](#the-window)
- [The eight steps](#the-eight-steps)
- [Using the new address](#using-the-new-address)
- [Living with it](#living-with-it)
- [Undoing everything](#undoing-everything)
- [Questions](#questions)

## Before you start

You need:

- **Your NAS's address at home** - what you type into the browser to open DSM today, for
  example `192.0.2.10` or `diskstation.local`. DSM's secure port is 5001 unless you changed it.
- **An administrator account** on the NAS, and its password. If the account uses two-factor
  sign-in, have the authenticator app at hand.
- **A domain of your own at Cloudflare**, and your Cloudflare login.
- **A name for the NAS** below that domain, for example `nas-lan.example.com`. It must be a
  *new* name. If you already reach the NAS from outside under some name, leave that one alone
  and choose a second one for home use.

You do not need to prepare anything on the NAS. In particular you do not have to switch on
SSH: the wizard does that when it needs it and switches it off again.

About ten minutes are enough, most of them waiting.

## The window

- **The header** shows how many steps are complete and, while the wizard works, a **Stop**
  button. Stopping is safe at any time: the step in progress is abandoned and can be run
  again.
- **How the pieces fit together** is a picture of the four parties - your browser, your NAS,
  Let's Encrypt and Cloudflare - that fills in as the set-up progresses.
- **The eight steps** on the left show where each step stands, always as a word and not by
  colour alone: *Not started*, *Working*, *Your turn*, *Done*, *Problem*. Click a step to
  read about it.
- **The step page** on the right explains what the step does and why, asks for what it
  needs, and lists *What happened* while it runs. **Check again** re-runs the step and
  everything after it; **How to do this step by hand instead** shows the same work as manual instructions.
- **Diagnostic log** at the bottom opens the technical record. It never contains a password
  or a token.

## The eight steps

### 1. Connect to the NAS

Type the address of the NAS, the name of an administrator and the password, and press
**Sign in**.

The wizard first checks that the address belongs to a home network - it refuses to set up a
NAS at a public address. Then it looks at the certificate DSM presents. Today that is one
the NAS made for itself, which nobody can check; so on first contact the wizard remembers
its fingerprint and from then on sends the password only to a server that presents the same
one. If the certificate ever differs, the wizard stops and asks. Choose **Trust this
certificate** only if you know why it changed - for example because you replaced it in DSM.

If DSM asks for a six-digit code, a field for it appears. The code is used once.

The account must be in the *administrators* group. The wizard changes nothing in this step.

### 2. Choose the home name

Type the name and press **Check this name**. The wizard asks public DNS:

- Does the name belong to a domain whose DNS is at Cloudflare?
- Is the name free? A name that already leads somewhere on the internet is in use, and the
  wizard refuses it - it never changes a name that is in use.
- Do the domain's CAA records allow Let's Encrypt to issue? Most domains have no CAA
  records, which means yes.

Then the page lists **what happens when you press Start**: every change, at Cloudflare and
on the NAS. Nothing has been changed up to here. Read the list and press **Start the
setup**. The approval is for this exact name; choosing another name asks again.

### 3. Create the DNS record

The wizard needs to create one DNS record, and later the NAS needs to prove the name to
Let's Encrypt. Both happen with an **API token** that you create:

1. Press **Open Cloudflare's token page**. Cloudflare opens with the form filled in:
   a name, and one permission - *DNS, Edit*.
2. Limit the token to your domain: where the form says which zones it is for - *All zones*,
   on older pages under *Zone Resources* - choose your domain instead.
3. Leave everything else as it is. At the bottom of the page continue to the summary, then
   create the token.
4. Copy the token - Cloudflare shows it once - and paste it into the wizard. Press **Use
   this token**.

The token can edit DNS records of this one domain and nothing else.

The wizard then creates the record: your name, pointing to the NAS's address at home, with
Cloudflare's proxy switched off ("DNS only"), marked with a comment so the wizard recognises
it later. If the name already has an address record at Cloudflare that the wizard did not
create, it stops and changes nothing; go back to step 2 and choose another name.

Sometimes Cloudflare lets a token edit records but not look the domain up by name. Then the
wizard asks for the **Zone ID**: it is on the domain's *Overview* page in the Cloudflare
dashboard, at the bottom right.

### 4. Prepare the NAS

Nothing for you to do. The wizard:

- switches on SSH in DSM if it was off, and connects as your administrator account;
- becomes root - the NAS's own administrator - with the password you typed;
- checks that the NAS has the tools it needs and reaches Let's Encrypt and Cloudflare;
- finds out how the NAS can hand a certificate to its own DSM;
- installs the certificate program **acme.sh** into `/usr/local/share/.acme.sh`, a folder
  that survives DSM updates.

### 5. Get the certificate

Nothing for you to do. The NAS asks Let's Encrypt for a certificate for your name. To prove
the name is yours it places a record named `_acme-challenge.<your name>` at Cloudflare, with
your token; Let's Encrypt reads it; the record is removed. This takes a minute or two, and
the page shows what the NAS reports.

From here on the token lives on the NAS, in the certificate program's configuration,
readable by root only. This PC forgets it. If you close the wizard before this step has
run, it asks for the token again next time - it was never saved.

### 6. Install it in DSM

Nothing for you to do. The NAS hands the certificate to DSM. For that one request it creates
a temporary administrator account, signs in with it, and deletes it again - so no DSM
password has to be stored anywhere, now or for future renewals.

The wizard then makes the certificate DSM's **default**, moves the services that used the
previous default over to it, and opens a fresh connection to check that DSM really presents
the new certificate. DSM restarts its web server for this, which can take half a minute.

The previous certificate is not deleted. Its name is remembered for the undo guide.

### 7. Schedule the renewal

Nothing for you to do. The wizard creates a task called **NAS Certificate renewal** in DSM's
Task Scheduler. It runs every day in the small hours, as root, and asks the certificate
program whether the certificate is due. Most days the answer is no and nothing happens. When
it is due - well before it expires - the NAS fetches a new certificate and hands it
to DSM, exactly as in steps 5 and 6.

To make sure this is more than a promise, the wizard starts the task once and reads its
result.

**Optional: prove it with a real renewal now.** Open the section of that name and press **Renew for real
now**. The NAS then really renews: a new certificate from Let's Encrypt, handed to DSM,
checked from this PC. It takes about two minutes. Do this once if you like to see it work,
not routinely - Let's Encrypt limits how many certificates one name gets per week.

If DSM refuses to create the task - some DSM versions insist on a click - the page shows the
script and the settings, with a **Copy the script** button. Create the task by hand and
press **Continue**.

### 8. Finish and verify

The wizard puts the NAS back the way it found it: SSH is switched off if the wizard
switched it on, the connection is closed. Then comes the real test, from this PC: the name
is looked up the way your browser will look it up, a secure connection is opened, and the
certificate is checked. Only if it is trusted without a warning is the set-up reported as
done. Finally the wizard signs out of DSM and forgets the password.

The page shows the address, a button to open it, the list of **what was changed** and
**how to undo everything**.

## Using the new address

Open `https://<your name>:5001` in any browser on any device **at home**. Bookmark it; the
old address still works but keeps showing the warning, because a certificate is valid for a
name and not for an address.

The same name works for the Synology apps on your phone while you are on your home Wi-Fi,
and for other services of the NAS that use DSM's default certificate.

Away from home the name leads nowhere. That is intended: nothing was opened to the internet.

## Living with it

- **Renewals happen by themselves.** You can see the task and its last result in DSM under
  *Control Panel, Task Scheduler*.
- **Run the wizard again whenever you like.** It asks for the password, looks at everything
  and changes nothing that is in order. If something has drifted - the task was switched
  off, the NAS got a new address - it puts that right and says what it did.
- **If the NAS gets a new address at home**, run the wizard again: it updates its own DNS
  record. Better still, give the NAS a fixed address in your router.
- **If you replace the API token** at Cloudflare, run the wizard again and paste the new
  one in step 3; step 5 stores it on the NAS.
- **If you never want to think about it again**, that works too. Should a renewal ever
  fail, the browser warning returns some weeks later - run the wizard then; step 7 shows
  what the NAS reported.

## Undoing everything

The last page of the wizard lists these steps with the names from your set-up. In order:

1. **The renewal task.** DSM, *Control Panel, Task Scheduler*: select *NAS Certificate
   renewal* and choose *Delete*.
2. **The certificate in DSM.** DSM, *Control Panel, Security, Certificate*: select the
   certificate DSM used before, choose *Action, Edit* and tick *Set as default certificate*.
   Then select *NAS Certificate - <your name>* and choose *Action, Delete*.
3. **The certificate program and the stored token.** Switch on SSH (DSM, *Control Panel,
   Terminal & SNMP, Enable SSH service*), sign in as an administrator and run
   `sudo rm -rf /usr/local/share/.acme.sh` - then switch SSH off again.
4. **The DNS record.** Cloudflare dashboard, your domain, *DNS, Records*: delete the A
   record with your name. Its comment starts with "NAS Certificate".
5. **The API token.** Cloudflare dashboard, *My Profile, API Tokens*: delete the token.
   This alone makes the copy on the NAS worthless at once.
6. **What this PC remembers.** Delete the folder `NasCertificate` under `%LOCALAPPDATA%`.
   It holds settings and logs, no secrets.

The issued certificate stays listed in the public certificate logs; that cannot be undone
and does no harm. It simply expires.

## Questions

**Why a name on my own domain? Why not just the address?**
Public certificate authorities issue certificates for names they can verify. A private
address cannot be verified by anyone, so nobody issues for it.

**Is my NAS reachable from the internet now?**
No. Nothing was opened. The DNS record contains a private address, which is of no use
outside your home.

**What can somebody see from outside?**
That a name such as `nas-lan.example.com` exists, that it points to a private address, and
that a certificate was issued for it. Choose a name you do not mind being public.

**Does the wizard keep my password?**
No. It is held in memory while the wizard runs and forgotten in the last step. It is not in
the settings and not in the log.

**Where is the Cloudflare token now?**
On the NAS only, in `/usr/local/share/.acme.sh`, in a file only root can read. See
[Security](SECURITY.md) for what that means.

**Why does the wizard need SSH?**
Installing a program and reading certificate files needs a shell on the NAS; DSM's web
interface offers no way to do it. SSH is on only while the wizard works.

**The wizard created a temporary account on my NAS?**
For a second or two, each time a certificate is handed to DSM. It is how the NAS signs in to
its own DSM without a stored password. It is deleted in the same breath; if a run is ever
interrupted in between, the next run removes the leftover.

**Can I use the certificate for other services on the NAS?**
Yes - whatever uses DSM's default certificate gets it. Under *Control Panel, Security,
Certificate, Settings* you can assign it per service.
