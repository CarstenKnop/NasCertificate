namespace NasCertificate.Core.Tests.Fakes;

/// <summary>
/// Stand-ins for secrets. None of them is real and none has ever been valid anywhere;
/// each is put together when the tests run, so that no file in the repository holds
/// anything shaped like a credential.
/// </summary>
public static class TestSecrets
{
    /// <summary>What a person might type as the DSM password: no particular shape at all.</summary>
    public static string Password { get; } = "not-a-real" + " pass phrase 7!";

    /// <summary>Forty URL-safe characters, the shape of a Cloudflare API token.</summary>
    public static string ApiToken { get; } = Repeat("fake_TOKEN-0", 4)[..40];

    /// <summary>Another token of the same shape.</summary>
    public static string OtherApiToken { get; } = Repeat("other-FAKE_1", 4)[..40];

    /// <summary>A token of the newer kind that belongs to an account instead of a person.</summary>
    public static string AccountToken { get; } = "cfat_" + Repeat("fakeACCOUNT0", 4)[..40];

    /// <summary>A session identifier as DSM hands one out.</summary>
    public static string SessionId { get; } = Repeat("fakeSID_", 6);

    public static string SynoToken { get; } = Repeat("fakeSYNO", 2);

    public static string ConfirmToken { get; } = Repeat("fakeCONFIRM-", 4);

    /// <summary>Three dot-separated runs with the tell-tale start of a JSON Web Token.</summary>
    public static string JsonWebToken { get; } = string.Join(
        '.',
        "eyJ" + Repeat("header", 3),
        "eyJ" + Repeat("payload", 5),
        Repeat("signature", 4));

    /// <summary>The frame of a private key with a made-up body.</summary>
    public static string PrivateKey { get; } =
        "-----BEGIN " + "PRIVATE KEY-----\n" + Repeat("FAKEKEYMATERIAL0", 4) + "\n" + Repeat("MOREFAKEMATERIAL", 4) + "\n-----END " + "PRIVATE KEY-----";

    private static string Repeat(string piece, int times) => string.Concat(Enumerable.Repeat(piece, times));
}
