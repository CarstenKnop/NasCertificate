using NasCertificate.Core.Cloudflare;
using NasCertificate.Core.Dsm;
using NasCertificate.Core.Net;
using NasCertificate.Core.Tests.Fakes;
using NasCertificate.Core.Wizard;

namespace NasCertificate.Core.Tests.Wizard.Steps;

public class ConnectStepTests
{
    private readonly TestWorld _world = new TestWorld().Typed();

    private Task<StepResult> RunAsync() => _world.RunAsync(_world.Connect);

    [Fact]
    public async Task The_first_contact_remembers_the_certificate_signs_in_and_changes_nothing_on_the_nas()
    {
        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal("Connected to DS923+ (DSM 7.2.2-72806) at " + Home.Nas + ".", result.Message);

        Assert.Equal(Home.Endpoint, _world.Session.Endpoint);
        Assert.Equal(Home.Nas, _world.Session.NasIp);
        Assert.Equal(Home.Account, _world.Session.Account);
        Assert.Equal(_world.Dsm.Info, _world.Session.Info);
        Assert.Equal(Certs.Sha('1'), _world.Session.CertificateAtStart?.Sha256);

        var saved = _world.Settings.Current;
        Assert.Equal(Home.Nas + ":5001", saved.NasAddress);
        Assert.Equal(Home.Account, saved.Account);
        Assert.Equal(new[] { Certs.Sha('1') }, saved.PinnedCertificates);

        Assert.True(_world.Trust.IsPinned(Certs.Sha('1')));
        Assert.Equal((Home.Endpoint, Home.Account, TestSecrets.Password, (string?)null), Assert.Single(_world.Dsm.SignIns));
        Assert.Equal(new[] { "SignIn", "GetTerminal", "GetInfo" }, _world.Dsm.Calls);
        Assert.Empty(_world.Session.Changes);
        Assert.Empty(_world.Nas.Logins);

        Assert.Contains(_world.Report.Infos, line => line.StartsWith("First contact: the certificate's fingerprint", StringComparison.Ordinal));
        Assert.Contains("SSH is switched off on the NAS. The wizard switches it on when it needs it and off again at the end.", _world.Report.Infos);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not an address!")]
    public async Task Without_a_usable_address_the_step_asks_for_one(string typed)
    {
        _world.Session.NasAddressInput = typed;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Empty(_world.Resolver.Lookups);
        Assert.Empty(_world.Probe.Probes);
        Assert.Empty(_world.Dsm.Calls);
    }

    [Fact]
    public async Task A_name_this_pc_cannot_find_is_asked_about()
    {
        _world.Session.NasAddressInput = "diskstation.example.net";

        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Contains("cannot find \"diskstation.example.net\"", result.Message, StringComparison.Ordinal);
        Assert.Empty(_world.Probe.Probes);
    }

    [Fact]
    public async Task A_name_is_followed_to_its_home_address()
    {
        _world.Session.NasAddressInput = "diskstation.example.net";
        _world.Resolver.Knows("diskstation.example.net", Home.Nas);

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(new NasEndpoint("diskstation.example.net", 5001), _world.Session.Endpoint);
        Assert.Equal(Home.Nas, _world.Session.NasIp);
    }

    [Fact]
    public async Task An_address_on_the_internet_is_refused_before_anything_is_sent_to_it()
    {
        _world.Session.NasAddressInput = Home.Public.ToString();

        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Contains("not an address on a home network", result.Message, StringComparison.Ordinal);
        Assert.Empty(_world.Probe.Probes);
        Assert.Empty(_world.Dsm.SignIns);
    }

    [Fact]
    public async Task A_nas_that_does_not_answer_is_asked_about_and_the_password_stays_here()
    {
        _world.Probe.Failures.Enqueue(new CertificateProbeException("Nothing answered at the address."));

        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.StartsWith("Nothing answered at the address. Check the address and the port", result.Message, StringComparison.Ordinal);
        Assert.Empty(_world.Dsm.SignIns);
    }

    [Fact]
    public async Task Without_a_password_the_certificate_is_looked_at_and_the_sign_in_asked_for()
    {
        _world.Session.Password = null;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Equal("Sign in with an administrator account of the NAS.", result.Message);
        Assert.Empty(_world.Dsm.SignIns);
        Assert.Equal(new[] { Certs.Sha('1') }, _world.Settings.Current.PinnedCertificates);
    }

    [Fact]
    public async Task A_certificate_that_differs_from_the_remembered_one_stops_the_step_before_the_password_is_sent()
    {
        _world.Settings.With(saved =>
        {
            saved.NasAddress = Home.Nas + ":5001";
            saved.PinnedCertificates = [Certs.Sha('1')];
        });
        _world.Probe.Serve = (_, _) => Certs.SelfSigned('2');

        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Contains("presents a different certificate than last time", result.Message, StringComparison.Ordinal);
        Assert.Equal(Certs.Sha('2'), _world.Session.ChangedCertificate?.Sha256);
        Assert.Empty(_world.Dsm.SignIns);
        Assert.Equal(new[] { Certs.Sha('1') }, _world.Settings.Current.PinnedCertificates);
        Assert.False(_world.Trust.IsPinned(Certs.Sha('2')));
    }

    [Fact]
    public async Task A_changed_certificate_the_person_accepts_is_trusted_alongside_the_old_one()
    {
        _world.Settings.With(saved =>
        {
            saved.NasAddress = Home.Nas + ":5001";
            saved.PinnedCertificates = [Certs.Sha('1')];
        });
        _world.Probe.Serve = (_, _) => Certs.SelfSigned('2');
        _world.Session.AcceptedCertificate = Certs.Sha('2');

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(new[] { Certs.Sha('1'), Certs.Sha('2') }, _world.Settings.Current.PinnedCertificates);
        Assert.Null(_world.Session.ChangedCertificate);
        Assert.Null(_world.Session.AcceptedCertificate);
        Assert.Single(_world.Dsm.SignIns);
    }

    [Fact]
    public async Task Accepting_one_certificate_does_not_accept_another()
    {
        _world.Settings.With(saved =>
        {
            saved.NasAddress = Home.Nas + ":5001";
            saved.PinnedCertificates = [Certs.Sha('1')];
        });
        _world.Probe.Serve = (_, _) => Certs.SelfSigned('3');
        _world.Session.AcceptedCertificate = Certs.Sha('2');

        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Empty(_world.Dsm.SignIns);
    }

    [Fact]
    public async Task Another_nas_at_another_address_is_a_first_contact_of_its_own()
    {
        _world.Settings.With(saved =>
        {
            saved.NasAddress = Home.Other + ":5001";
            saved.PinnedCertificates = [Certs.Sha('9')];
        });

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(new[] { Certs.Sha('1') }, _world.Settings.Current.PinnedCertificates);
        Assert.False(_world.Trust.IsPinned(Certs.Sha('9')));
    }

    [Fact]
    public async Task After_the_set_up_the_trusted_certificate_for_the_home_name_is_accepted_without_a_question()
    {
        _world.Settings.With(saved =>
        {
            saved.NasAddress = Home.Nas + ":5001";
            saved.HomeName = Home.Name;
            saved.PinnedCertificates = [Certs.Sha('1')];
        });
        _world.Probe.Serve = (_, _) => Certs.LetsEncrypt(Home.Name, Certs.Sha('A'), askedByName: false);

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(new[] { Certs.Sha('1') }, _world.Settings.Current.PinnedCertificates);
        Assert.Contains(_world.Report.Infos, line => line.EndsWith("which this PC trusts.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(SignInFailure.CodeRequired, true)]
    [InlineData(SignInFailure.CodeWrong, true)]
    [InlineData(SignInFailure.WrongNameOrPassword, false)]
    public async Task A_refused_sign_in_is_shown_and_says_whether_a_code_is_wanted(SignInFailure reason, bool codeWanted)
    {
        _world.Dsm.SignInFailures.Enqueue(new DsmSignInException(reason, "DSM said no."));

        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Equal("DSM said no.", result.Message);
        Assert.Equal(codeWanted, _world.Session.CodeRequired);
        Assert.Null(_world.Session.Endpoint);
    }

    [Fact]
    public async Task The_six_digit_code_is_used_once_and_then_forgotten()
    {
        _world.Session.SignInCode = "123456";

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal("123456", Assert.Single(_world.Dsm.SignIns).Code);
        Assert.Null(_world.Session.SignInCode);
        Assert.False(_world.Session.CodeRequired);
        Assert.Equal("a code 123456 here", _world.Secrets.Scrub("a code 123456 here"));
    }

    [Fact]
    public async Task The_password_is_known_to_the_filter_from_the_moment_it_is_used()
    {
        await RunAsync();

        Assert.DoesNotContain(TestSecrets.Password, _world.Secrets.Scrub("sent " + TestSecrets.Password + " to DSM"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_account_that_is_no_administrator_is_signed_out_again()
    {
        _world.Dsm.TerminalFailures.Enqueue(FakeDsm.Refusal("SYNO.Core.Terminal", "get"));

        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Contains("\"alex\" is not an administrator of the NAS", result.Message, StringComparison.Ordinal);
        Assert.False(_world.Dsm.IsSignedIn);
        Assert.Null(_world.Session.Endpoint);
    }

    [Fact]
    public async Task Dsm_6_is_too_old()
    {
        _world.Dsm.Info = new DsmInfo("DS216j", "DSM 6.2.4-25556");

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Equal("This NAS runs DSM 6.2.4-25556. The wizard needs DSM 7 or newer.", result.Message);
    }

    [Fact]
    public async Task Running_the_step_again_keeps_the_session_and_does_not_sign_in_twice()
    {
        await RunAsync();
        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Single(_world.Dsm.SignIns);
        Assert.Equal(new[] { Certs.Sha('1') }, _world.Settings.Current.PinnedCertificates);
    }

    [Fact]
    public async Task A_session_that_timed_out_in_between_is_replaced_by_a_new_sign_in()
    {
        await RunAsync();
        _world.Dsm.TerminalFailures.Enqueue(FakeDsm.SessionLost());

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(2, _world.Dsm.SignIns.Count);
    }
}

public class NameStepTests
{
    private readonly TestWorld _world = new TestWorld().Connected();

    public NameStepTests() => _world.Session.HomeNameInput = Home.Name;

    private Task<StepResult> RunAsync() => _world.RunAsync(_world.NameStep);

    private void Approve()
    {
        _world.Session.ChangesApproved = true;
        _world.Session.ApprovalIsFor = Home.Name;
    }

    [Fact]
    public async Task A_free_name_on_a_cloudflare_domain_is_checked_and_then_waits_for_the_go_ahead()
    {
        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Equal("Read what the set-up will change, then press \"Start the setup\".", result.Message);

        Assert.Equal(Home.Name, _world.Session.HomeName);
        Assert.Equal(Home.Zone, _world.Session.Zone?.Zone);
        Assert.Equal(Home.Name, _world.Session.ApprovalIsFor);
        Assert.False(_world.Session.ChangesApproved);
        Assert.Equal(Home.Name, _world.Trust.HomeName);

        Assert.Equal(string.Empty, _world.Settings.Current.HomeName);
        Assert.Equal(string.Empty, _world.Settings.Current.ApprovedName);

        Assert.Contains("nas-lan.example.com belongs to example.com, whose DNS is at Cloudflare.", _world.Report.Infos);
        Assert.Contains("nas-lan.example.com is free.", _world.Report.Infos);
    }

    [Fact]
    public async Task With_the_go_ahead_the_name_is_remembered_together_with_the_approval()
    {
        Approve();

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal("nas-lan.example.com can be used: it belongs to example.com at Cloudflare and nothing else uses it.", result.Message);
        Assert.Equal(Home.Name, _world.Settings.Current.HomeName);
        Assert.Equal(Home.Name, _world.Settings.Current.ApprovedName);
    }

    [Fact]
    public async Task What_was_typed_is_tidied_before_it_is_used()
    {
        _world.Session.HomeNameInput = "  https://NAS-LAN.Example.com:5001/  ";
        Approve();

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(Home.Name, _world.Session.HomeName);
    }

    [Fact]
    public async Task An_approval_for_one_name_does_not_carry_over_to_another()
    {
        _world.Session.ChangesApproved = true;
        _world.Session.ApprovalIsFor = "storage.example.com";
        _world.Settings.With(saved => saved.ApprovedName = "storage.example.com");

        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.False(_world.Session.ChangesApproved);
        Assert.Equal(Home.Name, _world.Session.ApprovalIsFor);
        Assert.Equal("storage.example.com", _world.Settings.Current.ApprovedName);
    }

    [Fact]
    public async Task An_approval_given_in_an_earlier_run_still_counts_for_the_same_name()
    {
        _world.Settings.With(saved => saved.ApprovedName = Home.Name);

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
    }

    [Theory]
    [InlineData("")]
    [InlineData("nas")]
    [InlineData("nas lan.example.com")]
    public async Task What_is_no_host_name_is_asked_about_without_a_lookup(string typed)
    {
        _world.Session.HomeNameInput = typed;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Empty(_world.Dns.Queries);
        Assert.Null(_world.Session.HomeName);
    }

    [Fact]
    public async Task A_name_on_a_domain_nobody_knows_is_asked_about()
    {
        _world.Session.HomeNameInput = "nas-lan.example.org";

        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Contains("Public DNS knows no domain that nas-lan.example.org could belong to", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_domain_whose_dns_is_elsewhere_cannot_be_used()
    {
        _world.Session.HomeNameInput = "nas-lan.example.org";
        _world.Dns.WithNameServers("example.org", "ns1.registrar.example.net", "ns2.registrar.example.net");

        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Contains("The DNS of example.org is not at Cloudflare", result.Message, StringComparison.Ordinal);
        Assert.Contains("ns1.registrar.example.net", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_domain_itself_is_not_a_name_for_the_nas()
    {
        _world.Session.HomeNameInput = Home.Zone;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Equal("example.com is the domain itself. Choose a name below it for the NAS, for example nas-lan.example.com.", result.Message);
    }

    [Fact]
    public async Task A_name_that_leads_to_the_internet_is_in_use_and_is_refused()
    {
        _world.Session.HomeNameInput = "nas.example.com";
        _world.Dns.WithAddress("nas.example.com", Home.Public.ToString());
        _world.Session.ChangesApproved = true;
        _world.Session.ApprovalIsFor = "nas.example.com";

        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Contains("nas.example.com is already in use", result.Message, StringComparison.Ordinal);
        Assert.Contains("The wizard never changes a name that is in use.", result.Message, StringComparison.Ordinal);
        Assert.Contains("for example nas-lan.example.com.", result.Message, StringComparison.Ordinal);
        Assert.Null(_world.Session.HomeName);
        Assert.Equal(string.Empty, _world.Settings.Current.HomeName);
    }

    [Fact]
    public async Task A_name_that_is_an_alias_is_in_use_too()
    {
        _world.Session.HomeNameInput = "nas.example.com";
        _world.Dns.With(
            "nas.example.com",
            "A",
            new DnsRecord("nas.example.com", DnsAnswer.TypeCname, "tunnel.example.net"),
            new DnsRecord("tunnel.example.net", DnsAnswer.TypeA, Home.Public.ToString()));

        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Contains("public DNS answers with an alias to tunnel.example.net", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_name_that_already_points_to_the_nas_goes_on()
    {
        _world.Dns.WithAddress(Home.Name, Home.Nas.ToString());
        Approve();

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Contains("nas-lan.example.com already points to the NAS.", _world.Report.Infos);
    }

    [Fact]
    public async Task A_name_that_points_to_another_home_address_is_left_for_the_next_step_to_judge()
    {
        _world.Dns.WithAddress(Home.Name, Home.Other.ToString());
        Approve();

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Contains(_world.Report.Warnings, line => line.Contains("it is updated only if this wizard created it", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_wildcard_record_does_not_make_every_name_look_taken()
    {
        _world.Dns.WithAddress(Home.Name, Home.Public.ToString());
        _world.Dns.WithAddress(Core.Wizard.Steps.NameStep.WildcardProbeLabel + ".example.com", Home.Public.ToString());
        Approve();

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Contains(_world.Report.Infos, line => line.StartsWith("example.com has a wildcard record", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_caa_record_that_keeps_lets_encrypt_out_stops_the_set_up_before_anything_is_changed()
    {
        _world.Dns.With(Home.Zone, "CAA", new DnsRecord(Home.Zone, DnsAnswer.TypeCaa, "0 issue \"pki.goog\""));
        Approve();

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.StartsWith("example.com has CAA records", result.Message, StringComparison.Ordinal);
        Assert.Contains("\"letsencrypt.org\"", result.Message, StringComparison.Ordinal);
        Assert.Null(_world.Session.HomeName);
    }

    [Fact]
    public async Task Before_step_1_the_step_says_so()
    {
        var world = new TestWorld();
        world.Session.HomeNameInput = Home.Name;

        var failure = await Assert.ThrowsAsync<NeedsYouException>(() => world.RunAsync(world.NameStep));

        Assert.Contains("step 1", failure.Message, StringComparison.Ordinal);
    }
}
