using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Blake3;
using DRN.Framework.Utils.Auth.MFA;
using DRN.Framework.Utils.Data.Hashing;

namespace DRN.Test.Unit.Tests.Framework.Utils.Auth.MFA;

public class IdentityMfaSecretProtectorTests
{
    private const string RotationSeed = "WQ4NQf!kB7sXUS28GrHk!Km9yLVqwP64JstdR_8U1s9cuZ6jNYw0bn3QKx2x8H";

    private static AppSecuritySettings CreateSecuritySettings(string seed = "UnitTestMfaSecretProtectorSeed_1234567890!Aa") =>
        new(new DrnAppFeatures { SeedKey = seed });

    [Fact]
    public void AuthenticatorKey_Should_RoundTrip_With_Ae1_Prefix_And_Random_Nonces()
    {
        using var protector = new DrnIdentityMfaSecretProtector(CreateSecuritySettings());
        const string userId = "user-1";
        const string rawKey = "JBSWY3DPEHPK3PXP";

        var first = protector.ProtectAuthenticatorKey(userId, rawKey);
        var second = protector.ProtectAuthenticatorKey(userId, rawKey);

        first.Should().StartWith("ae1:").And.NotBe(rawKey);
        second.Should().StartWith("ae1:").And.NotBe(first);
        protector.IsProtectedAuthenticatorKey(first).Should().BeTrue();
        protector.IsProtectedAuthenticatorKey(rawKey).Should().BeFalse();
        protector.IsProtectedAuthenticatorKey(null).Should().BeFalse();

        protector.UnprotectAuthenticatorKey(userId, first).Should().Be(rawKey);
        protector.UnprotectAuthenticatorKey(userId, second).Should().Be(rawKey);
        var readPlaintext = () => protector.UnprotectAuthenticatorKey(userId, rawKey);
        readPlaintext.Should().Throw<CryptographicException>();
    }

    [Theory]
    [DataInlineUnit((string?)null)]
    [DataInlineUnit("0123456789abcdef0123456789abcdef")]
    public void Protected_Value_Checks_Should_Not_Allocate_After_Warmup(string? keyId)
    {
        var features = new DrnAppFeatures { ActiveMfaKeyId = keyId };
        if (keyId != null) features.MfaProtectionKeys.Add(keyId, RotationSeed);
        using var protector = new DrnIdentityMfaSecretProtector(CreateSecuritySettings(), features);
        var key = protector.ProtectAuthenticatorKey("user", "secret");
        var code = protector.ProtectRecoveryCodes("user", ["one"])[0];
        protector.IsProtectedAuthenticatorKey(key).Should().BeTrue();
        protector.IsProtectedRecoveryCode(code).Should().BeTrue();

        var before = GC.GetAllocatedBytesForCurrentThread();
        var recognized = 0;
        for (var i = 0; i < 1000; i++)
        {
            if (protector.IsProtectedAuthenticatorKey(key)) recognized++;
            if (protector.IsProtectedRecoveryCode(code)) recognized++;
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        recognized.Should().Be(2000);
        allocated.Should().Be(0);
    }

    [Fact]
    public void Standalone_Registration_Should_Reject_Discarded_Rotation_Settings()
    {
        var features = new DrnAppFeatures { ActiveMfaKeyId = "blue" };
        var settings = new AppSecuritySettings(features);
        var create = () => new DrnIdentityMfaSecretProtector(settings);
        create.Should().Throw<ConfigurationException>().WithMessage("*DrnAppFeatures*");

        var missingKey = () => new DrnIdentityMfaSecretProtector(settings, features);
        missingKey.Should().Throw<ConfigurationException>().WithMessage("*ActiveMfaKeyId*");
    }

    [Theory]
    [DataInlineUnit((string?)null)]
    [DataInlineUnit(" ")]
    [DataInlineUnit("weak")]
    public void Rotation_Should_Reject_Invalid_Seeds(string? seed)
    {
        var features = new DrnAppFeatures { ActiveMfaKeyId = "blue", MfaProtectionKeys = new() { ["blue"] = seed! } };
        var create = () => new DrnIdentityMfaSecretProtector(CreateSecuritySettings(), features);
        create.Should().Throw<ConfigurationException>();
    }

    [Fact]
    public void Rotation_Should_Read_Retained_Versions_And_Reject_Retired_Keys()
    {
        const string second = "6QAP6sj2Kr3Wz!tSE3W0hG347_-b3TJmPqF8mw0JZTK05wVPGvLQq3Y2jabMTm";
        var seedSettings = CreateSecuritySettings();
        using var legacy = new DrnIdentityMfaSecretProtector(seedSettings);
        using var original = new DrnIdentityMfaSecretProtector(seedSettings,
            new DrnAppFeatures { ActiveMfaKeyId = "first", MfaProtectionKeys = new() { ["first"] = RotationSeed } });
        using var rotated = new DrnIdentityMfaSecretProtector(seedSettings,
            new DrnAppFeatures { ActiveMfaKeyId = "second", MfaProtectionKeys = new() { ["first"] = RotationSeed, ["second"] = second } });
        using var retired = new DrnIdentityMfaSecretProtector(seedSettings,
            new DrnAppFeatures { ActiveMfaKeyId = "second", MfaProtectionKeys = new() { ["second"] = second } });
        var legacyKey = legacy.ProtectAuthenticatorKey("user", "legacy-secret");
        var legacyCodes = legacy.ProtectRecoveryCodes("user", ["legacy-code"]).ToArray();
        var key = original.ProtectAuthenticatorKey("user", "secret");
        var codes = original.ProtectRecoveryCodes("user", ["one"]).ToArray();
        rotated.UnprotectAuthenticatorKey("user", key).Should().Be("secret");
        rotated.IsProtectedRecoveryCode(codes[0]).Should().BeTrue();
        rotated.IsProtectedAuthenticatorKey("ae2::payload").Should().BeFalse();
        rotated.IsProtectedAuthenticatorKey("ae2:first").Should().BeFalse();
        rotated.IsProtectedAuthenticatorKey("ae2:First:payload").Should().BeFalse();
        rotated.IsProtectedAuthenticatorKey("ae2:first-extra:payload").Should().BeFalse();
        retired.IsProtectedAuthenticatorKey(key).Should().BeFalse();
        rotated.FindMatchingRecoveryCodeIndex("user", codes, "one").Should().Be(0);
        rotated.ProtectAuthenticatorKey("user", "secret").Should().StartWith("ae2:second:");
        retired.IsProtectedRecoveryCode(codes[0]).Should().BeFalse();
        var readRetired = () => retired.UnprotectAuthenticatorKey("user", key);
        readRetired.Should().Throw<CryptographicException>();
        retired.UnprotectAuthenticatorKey("user", legacyKey).Should().Be("legacy-secret");
        retired.FindMatchingRecoveryCodeIndex("user", legacyCodes, "legacy-code").Should().Be(0);
    }

    [Fact]
    public void AuthenticatorKey_Should_Reject_CrossUser_And_Malformed_Payloads()
    {
        using var protector = new DrnIdentityMfaSecretProtector(CreateSecuritySettings());
        var protectedKey = protector.ProtectAuthenticatorKey("user-1", "JBSWY3DPEHPK3PXP");

        var wrongUser = () => protector.UnprotectAuthenticatorKey("user-2", protectedKey);
        wrongUser.Should().Throw<CryptographicException>();

        var badBase64 = () => protector.UnprotectAuthenticatorKey("user-1", "ae1:not!valid!base64");
        badBase64.Should().Throw<CryptographicException>();

        var truncated = () => protector.UnprotectAuthenticatorKey("user-1", "ae1:AAAA");
        truncated.Should().Throw<CryptographicException>();

        var tampered = protectedKey[..10] + (protectedKey[10] == 'A' ? 'B' : 'A') + protectedKey[11..];
        var tamperedAct = () => protector.UnprotectAuthenticatorKey("user-1", tampered);
        tamperedAct.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void RecoveryCodes_Should_Use_Keyed_PerUser_Mac1_And_Reject_Invalid_Or_CrossUser_Codes()
    {
        using var protector = new DrnIdentityMfaSecretProtector(CreateSecuritySettings());
        string[] codes = ["aaaaa-bbbbb", "ccccc-ddddd"];

        var protectedCodes = protector.ProtectRecoveryCodes("user-1", codes);

        protectedCodes.Should().HaveCount(2);
        protectedCodes.Should().AllSatisfy(entry =>
        {
            entry.Should().StartWith("mac1:");
            protector.IsProtectedRecoveryCode(entry).Should().BeTrue();
        });
        protector.IsProtectedRecoveryCode("aaaaa-bbbbb").Should().BeFalse();
        protector.IsProtectedRecoveryCode(null).Should().BeFalse();
        protector.IsProtectedRecoveryCode("mac1:invalid").Should().BeFalse();

        string[] stored = [.. protectedCodes];
        protector.FindMatchingRecoveryCodeIndex("user-1", stored, "aaaaa-bbbbb").Should().Be(0);
        protector.FindMatchingRecoveryCodeIndex("user-1", stored, "ccccc-ddddd").Should().Be(1);
        protector.FindMatchingRecoveryCodeIndex("user-1", stored, "wrong-code").Should().Be(-1);
        protector.FindMatchingRecoveryCodeIndex("user-2", stored, "aaaaa-bbbbb").Should().Be(-1);
        protector.FindMatchingRecoveryCodeIndex("user-1", stored, "").Should().Be(-1);
        protector.FindMatchingRecoveryCodeIndex("user-1", stored, new string('a', 65)).Should().Be(-1);
        protector.FindMatchingRecoveryCodeIndex("user-1", [], "aaaaa-bbbbb").Should().Be(-1);

        string[] mixedAndMalformed = ["legacy-plain", "mac1:", "mac1:A", "mac1:not!base64", "mac1:AAAA", "mac1:" + new string('A', 64), stored[1]];
        protector.FindMatchingRecoveryCodeIndex("user-1", mixedAndMalformed, "legacy-plain").Should().Be(-1);
        protector.FindMatchingRecoveryCodeIndex("user-1", mixedAndMalformed, "ccccc-ddddd").Should().Be(6);
    }

    [Fact]
    public void RecoveryCodes_Should_Compute_LengthFramed_Blake3_Keyed_Mac_And_Prevent_Boundary_Ambiguity()
    {
        var settings = CreateSecuritySettings();
        using var protector = new DrnIdentityMfaSecretProtector(settings);
        const string userId = "user-1";
        const string code = "aaaaa-bbbbb";

        var protectedCode = protector.ProtectRecoveryCodes(userId, [code]).Single();

        using var derivedKey = Blake3KeyDerivation.Derive32ByteKey(
            Encoding.UTF8.GetBytes(settings.AppHashKey),
            "DRN.Framework.Utils IdentityMfaSecretProtector RecoveryCode v1");
        var userIdBytes = Encoding.UTF8.GetBytes(userId);
        var codeBytes = Encoding.UTF8.GetBytes(code);
        var framedPayload = new byte[sizeof(int) + userIdBytes.Length + codeBytes.Length];
        BinaryPrimitives.WriteInt32BigEndian(framedPayload, userIdBytes.Length);
        userIdBytes.CopyTo(framedPayload, sizeof(int));
        codeBytes.CopyTo(framedPayload, sizeof(int) + userIdBytes.Length);

        Span<byte> expectedBlake3 = stackalloc byte[32];
        using (var hasher = Hasher.NewKeyed(derivedKey.Span))
        {
            hasher.Update(framedPayload);
            hasher.Finalize(expectedBlake3);
        }

        var expectedMac = "mac1:" + Base64Url.EncodeToString(expectedBlake3);
        var hmacSha256Mac = "mac1:" + Base64Url.EncodeToString(HMACSHA256.HashData(derivedKey.Span, framedPayload));

        protectedCode.Should().Be(expectedMac);
        protectedCode.Should().NotBe(hmacSha256Mac);
        protector.ProtectRecoveryCodes("ab", ["cd"]).Single()
            .Should().NotBe(protector.ProtectRecoveryCodes("a", ["bcd"]).Single());
    }

    [Fact]
    public void ProtectRecoveryCodes_Should_Skip_Key_Derivation_When_Collection_Is_Empty()
    {
        var settings = Substitute.For<IAppSecuritySettings>();
        settings.AppHashKey.Returns(_ => throw new InvalidOperationException("Key derivation must not run for empty codes."));
        using var protector = new DrnIdentityMfaSecretProtector(settings);

        var result = protector.ProtectRecoveryCodes("user-1", []);

        result.Should().BeEmpty();
    }

    [Fact]
    public void Protector_Should_Validate_Arguments_Cancellation_And_Disposal()
    {
        var nullSettings = () => new DrnIdentityMfaSecretProtector(null!);
        nullSettings.Should().Throw<ArgumentNullException>().WithParameterName("securitySettings");

        using var protector = new DrnIdentityMfaSecretProtector(CreateSecuritySettings());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var blankUser = () => protector.ProtectAuthenticatorKey(" ", "SECRET");
        blankUser.Should().Throw<ArgumentException>().WithParameterName("userId");

        var nullKey = () => protector.ProtectAuthenticatorKey("user-1", null!);
        nullKey.Should().Throw<ArgumentNullException>().WithParameterName("key");

        var nullStored = () => protector.UnprotectAuthenticatorKey("user-1", null!);
        nullStored.Should().Throw<ArgumentNullException>().WithParameterName("storedValue");

        var nullCodes = () => protector.ProtectRecoveryCodes("user-1", null!);
        nullCodes.Should().Throw<ArgumentNullException>().WithParameterName("recoveryCodes");

        var nullCodeItem = () => protector.ProtectRecoveryCodes("user-1", [null!]);
        nullCodeItem.Should().Throw<ArgumentNullException>();

        var emptyCodeItem = () => protector.ProtectRecoveryCodes("user-1", [""]);
        emptyCodeItem.Should().Throw<ArgumentException>();

        var oversizedCodeItem = () => protector.ProtectRecoveryCodes("user-1", [new string('a', 65)]);
        oversizedCodeItem.Should().Throw<ArgumentException>();

        var canceledProtect = () => protector.ProtectRecoveryCodes("user-1", ["code-1"], cts.Token);
        canceledProtect.Should().Throw<OperationCanceledException>();

        var canceledFind = () => protector.FindMatchingRecoveryCodeIndex("user-1", ["mac1:AAAA"], "code-1", cts.Token);
        canceledFind.Should().Throw<OperationCanceledException>();

        protector.Dispose();
        protector.Dispose();

        var disposedProtect = () => protector.ProtectAuthenticatorKey("user-1", "SECRET");
        disposedProtect.Should().Throw<ObjectDisposedException>();

        var disposedUnprotect = () => protector.UnprotectAuthenticatorKey("user-1", "SECRET");
        disposedUnprotect.Should().Throw<ObjectDisposedException>();

        var disposedCodes = () => protector.ProtectRecoveryCodes("user-1", []);
        disposedCodes.Should().Throw<ObjectDisposedException>();

        var disposedFind = () => protector.FindMatchingRecoveryCodeIndex("user-1", [], "code-1");
        disposedFind.Should().Throw<ObjectDisposedException>();
    }
}
