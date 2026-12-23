using System.Buffers.Text;
using System.Formats.Cbor;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NSec.Cryptography;

namespace VehicleVision.PleasanterTools.Core.Passkey.Tests;

public sealed class PleasanterPasskeyVerifierTests
{
    private const string RpId = "pleasanter.example.test";
    private const string Origin = "https://wrapper.example.test";
    private const byte UserPresent = 0x01;
    private const byte UserVerified = 0x04;

    public enum Algorithm
    {
        Ed25519,
        Es256,
        Rs256,
    }

    [Theory]
    [InlineData(Algorithm.Ed25519)]
    [InlineData(Algorithm.Es256)]
    [InlineData(Algorithm.Rs256)]
    public async Task 本体の形式の公開鍵で署名を検証できる(Algorithm algorithm)
    {
        using var context = new Context(algorithm);

        var result = await context.SignInAsync(new Assertion());

        Assert.Equal(new PleasanterPasskeyResult(PleasanterPasskeyStatus.Succeeded, 42), result);
    }

    [Fact]
    public async Task チャレンジは一回しか使えない()
    {
        using var context = new Context();
        var json = context.Respond(await context.BeginAsync(), new Assertion());

        Assert.True((await context.CompleteAsync(json)).Succeeded);
        Assert.Equal(PleasanterPasskeyStatus.ChallengeMissing, (await context.CompleteAsync(json)).Status);
    }

    [Fact]
    public async Task 別のチャレンジへの署名は通らない()
    {
        using var context = new Context();
        var old = context.Respond(await context.BeginAsync(), new Assertion());
        await context.BeginAsync();

        Assert.Equal(PleasanterPasskeyStatus.VerificationFailed, (await context.CompleteAsync(old)).Status);
    }

    [Theory]
    [InlineData("https://evil.example.test", RpId, UserPresent | UserVerified, false)]
    [InlineData(Origin, "other.example.test", UserPresent | UserVerified, false)]
    [InlineData(Origin, RpId, UserPresent, false)]
    [InlineData(Origin, RpId, UserVerified, false)]
    [InlineData(Origin, RpId, UserPresent | UserVerified, true)]
    public async Task オリジンとRpIdと利用者の確認と署名が合わなければ通らない(string origin, string rpId, int flags, bool badSignature)
    {
        using var context = new Context();

        var result = await context.SignInAsync(new Assertion(origin, rpId, (byte)flags, BadSignature: badSignature));

        Assert.Equal(PleasanterPasskeyStatus.VerificationFailed, result.Status);
    }

    [Fact]
    public async Task 利用者ハンドルが本体の利用者と違えば通らない()
    {
        using var context = new Context();

        var result = await context.SignInAsync(new Assertion(UserHandle: "43"));

        Assert.Equal(PleasanterPasskeyStatus.VerificationFailed, result.Status);
    }

    [Fact]
    public async Task 大文字小文字だけが違う資格情報IDは別物とする()
    {
        using var context = new Context();
        context.Record = context.Record! with { CredentialId = context.Record.CredentialId.ToUpperInvariant() };

        var result = await context.SignInAsync(new Assertion());

        Assert.Equal(PleasanterPasskeyStatus.UnknownCredential, result.Status);
    }

    [Fact]
    public async Task 本体に無い資格情報は通らない()
    {
        using var context = new Context();
        context.Record = null;

        Assert.Equal(PleasanterPasskeyStatus.UnknownCredential, (await context.SignInAsync(new Assertion())).Status);
    }

    [Theory]
    [InlineData(10u, 0u, 11u, true)]
    [InlineData(10u, 0u, 10u, false)]
    [InlineData(10u, 0u, 0u, false)]
    [InlineData(0u, 0u, 0u, true)]
    [InlineData(5u, 20u, 20u, false)]
    [InlineData(5u, 20u, 21u, true)]
    public async Task カウンターは本体と保管の大きい方より進んでいることを求める(uint database, uint stored, uint signCount, bool accepted)
    {
        using var context = new Context();
        if (stored > 0)
        {
            Assert.True((await context.SignInAsync(new Assertion(SignCount: stored))).Succeeded);
        }

        context.SetCounter(database);
        var result = await context.SignInAsync(new Assertion(SignCount: signCount));

        Assert.Equal(accepted ? PleasanterPasskeyStatus.Succeeded : PleasanterPasskeyStatus.CounterRejected, result.Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("null")]
    public async Task 読めない応答は通らない(string? response)
    {
        using var context = new Context();
        await context.BeginAsync();

        Assert.Equal(PleasanterPasskeyStatus.InvalidResponse, (await context.CompleteAsync(response)).Status);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"PublicKey\":\"\"}")]
    [InlineData("{\"PublicKey\":\"AAAA\",\"SignCount\":-1}")]
    public async Task 読めない保存値は通らない(string passkeyData)
    {
        using var context = new Context();
        context.Record = context.Record! with { PasskeyData = passkeyData };

        Assert.Equal(PleasanterPasskeyStatus.InvalidRecord, (await context.SignInAsync(new Assertion())).Status);
    }

    [Fact]
    public async Task 期限が切れたチャレンジは使えない()
    {
        var time = new ManualTime();
        var store = new InMemoryPleasanterPasskeyChallengeStore(time);
        await store.SaveAsync("t", "{}", time.GetUtcNow().AddMinutes(5), CancellationToken.None);
        time.Now = time.Now.AddMinutes(5);

        Assert.Null(await store.TakeAsync("t", CancellationToken.None));
    }

    [Theory]
    [InlineData("example.test", "http://wrapper.example.test")]
    [InlineData("example.test", "https://wrapper.example.test/path")]
    [InlineData("192.0.2.1", "https://wrapper.example.test")]
    [InlineData("Example.test", "https://wrapper.example.test")]
    public void 使えないRpIdとオリジンは作成で拒否する(string rpId, string origin) =>
        Assert.Throws<ArgumentException>(() => new PleasanterPasskeyVerifier(
            new PleasanterPasskeyOptions(rpId, origin), new Context(),
            new InMemoryPleasanterPasskeyChallengeStore(), new InMemoryPleasanterPasskeyCounterStore()));

    [Fact]
    public void 保存値の型は文字列にしても資格情報を出さない()
    {
        var text = new PleasanterPasskeyRecord("secret-id", 1, "secret-data").ToString();

        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
    }

    private sealed record Assertion(
        string Origin = Origin,
        string RpId = RpId,
        byte Flags = UserPresent | UserVerified,
        uint SignCount = 1,
        string UserHandle = "42",
        bool BadSignature = false);

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>試験用の認証器と、本体の資格情報の保管の代わり。</summary>
    private sealed class Context : IPleasanterPasskeyStore, IDisposable
    {
        private readonly byte[] credentialId = RandomNumberGenerator.GetBytes(32);
        private readonly ECDsa? ec;
        private readonly RSA? rsa;
        private readonly Key? ed;
        private readonly string publicKey;
        private readonly PleasanterPasskeyVerifier verifier;

        public Context(Algorithm algorithm = Algorithm.Ed25519)
        {
            var cose = new CborWriter();
            switch (algorithm)
            {
                case Algorithm.Es256:
                    ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                    var point = ec.ExportParameters(false).Q;
                    cose.WriteStartMap(5);
                    Write(cose, 1, 2);
                    Write(cose, 3, -7);
                    Write(cose, -1, 1);
                    Write(cose, -2, point.X!);
                    Write(cose, -3, point.Y!);
                    break;
                case Algorithm.Rs256:
                    rsa = RSA.Create(2048);
                    var parameters = rsa.ExportParameters(false);
                    cose.WriteStartMap(4);
                    Write(cose, 1, 3);
                    Write(cose, 3, -257);
                    Write(cose, -1, parameters.Modulus!);
                    Write(cose, -2, parameters.Exponent!);
                    break;
                default:
                    ed = Key.Create(SignatureAlgorithm.Ed25519);
                    cose.WriteStartMap(4);
                    Write(cose, 1, 1);
                    Write(cose, 3, -8);
                    Write(cose, -1, 6);
                    Write(cose, -2, ed.PublicKey.Export(KeyBlobFormat.RawPublicKey));
                    break;
            }

            cose.WriteEndMap();
            publicKey = Convert.ToBase64String(cose.Encode());
            Record = new PleasanterPasskeyRecord(Base64Url.EncodeToString(credentialId), 42, string.Empty);
            SetCounter(0);
            verifier = new PleasanterPasskeyVerifier(
                new PleasanterPasskeyOptions(RpId, Origin), this,
                new InMemoryPleasanterPasskeyChallengeStore(), new InMemoryPleasanterPasskeyCounterStore());
        }

        public PleasanterPasskeyRecord? Record { get; set; }

        public void SetCounter(uint value) =>
            Record = Record! with { PasskeyData = JsonSerializer.Serialize(new { PublicKey = publicKey, SignCount = value }) };

        public Task<PleasanterPasskeyRecord?> FindAsync(string id, CancellationToken cancellationToken) =>
            Task.FromResult(Record is not null && string.Equals(Record.CredentialId, id, StringComparison.OrdinalIgnoreCase)
                ? Record
                : null);

        public Task<string> BeginAsync() => verifier.BeginAsync("ticket", CancellationToken.None);

        public Task<PleasanterPasskeyResult> CompleteAsync(string? response) =>
            verifier.CompleteAsync("ticket", response, CancellationToken.None);

        public async Task<PleasanterPasskeyResult> SignInAsync(Assertion assertion) =>
            await CompleteAsync(Respond(await BeginAsync(), assertion));

        public string Respond(string options, Assertion assertion)
        {
            using var document = JsonDocument.Parse(options);
            var clientData = JsonSerializer.SerializeToUtf8Bytes(new
            {
                type = "webauthn.get",
                challenge = document.RootElement.GetProperty("challenge").GetString(),
                origin = assertion.Origin,
            });
            var counter = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(counter, assertion.SignCount);
            byte[] authenticatorData =
                [.. SHA256.HashData(Encoding.UTF8.GetBytes(assertion.RpId)), assertion.Flags, .. counter];
            byte[] signed = [.. authenticatorData, .. SHA256.HashData(clientData)];
            var signature = ec is not null
                ? ec.SignData(signed, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)
                : rsa is not null
                    ? rsa.SignData(signed, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                    : SignatureAlgorithm.Ed25519.Sign(ed!, signed);
            if (assertion.BadSignature)
            {
                signature[^1] ^= 1;
            }

            var id = Base64Url.EncodeToString(credentialId);
            return JsonSerializer.Serialize(new
            {
                id,
                rawId = id,
                type = "public-key",
                clientExtensionResults = new { },
                response = new
                {
                    authenticatorData = Base64Url.EncodeToString(authenticatorData),
                    clientDataJSON = Base64Url.EncodeToString(clientData),
                    signature = Base64Url.EncodeToString(signature),
                    userHandle = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(assertion.UserHandle)),
                },
            });
        }

        public void Dispose()
        {
            ec?.Dispose();
            rsa?.Dispose();
            ed?.Dispose();
        }

        private static void Write(CborWriter writer, int key, int value)
        {
            writer.WriteInt32(key);
            writer.WriteInt32(value);
        }

        private static void Write(CborWriter writer, int key, byte[] value)
        {
            writer.WriteInt32(key);
            writer.WriteByteString(value);
        }
    }
}
