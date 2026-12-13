using DRN.Framework.Utils.Auth.MFA;

namespace DRN.Test.Unit.Tests.Framework.Utils.Auth.MFA;

public class TotpUtilsTests
{
    // RFC 6238 Appendix B defines the HMAC-SHA1 test secret as the 20 US-ASCII bytes
    // "12345678901234567890". This is its unpadded RFC 4648 Base32 equivalent used by authenticator APIs.
    // References: https://www.rfc-editor.org/rfc/rfc6238.html#appendix-B
    //             https://www.rfc-editor.org/rfc/rfc4648.html#section-6
    private const string Rfc6238Sha1SharedKeyBase32 = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";

    [Fact]
    public void Replay_Window_Should_Keep_Counter_Positions_At_The_Epoch_And_The_Last_Timestamp()
    {
        var epoch = DateTimeOffset.UnixEpoch;
        var code = TotpUtils.GenerateTotpCode(Rfc6238Sha1SharedKeyBase32, epoch);
        AuthenticatorReplay.Consume(Rfc6238Sha1SharedKeyBase32, code, epoch, null).Should().Be("0:4");
        AuthenticatorReplay.Consume(Rfc6238Sha1SharedKeyBase32, code, epoch.AddSeconds(60), "0:4").Should().BeNull();

        var last = DateTimeOffset.MaxValue;
        var finalCode = TotpUtils.GenerateTotpCode(Rfc6238Sha1SharedKeyBase32, last);
        var marker = AuthenticatorReplay.Consume(Rfc6238Sha1SharedKeyBase32, finalCode, last, null);
        marker.Should().NotBeNull();
        AuthenticatorReplay.Consume(Rfc6238Sha1SharedKeyBase32, finalCode, last, marker).Should().BeNull();
    }

    [Fact]
    public void Authenticator_Should_Spend_All_Five_Steps_Independently_And_Reject_Reuse_After_Window_Moves()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_111_111_109);
        string? state = null;
        foreach (var offset in new[] { 2, -2, 0, -1, 1 })
        {
            var code = TotpUtils.GenerateTotpCode(Rfc6238Sha1SharedKeyBase32, now.AddSeconds(offset * 30));
            state = AuthenticatorReplay.Consume(Rfc6238Sha1SharedKeyBase32, code, now, state);
            state.Should().NotBeNull();
            AuthenticatorReplay.Consume(Rfc6238Sha1SharedKeyBase32, code, now, state).Should().BeNull();
        }
        var newest = TotpUtils.GenerateTotpCode(Rfc6238Sha1SharedKeyBase32, now.AddSeconds(60));
        AuthenticatorReplay.Consume(Rfc6238Sha1SharedKeyBase32, newest, now.AddSeconds(30), state).Should().BeNull();
        AuthenticatorReplay.Consume(Rfc6238Sha1SharedKeyBase32, newest, now.AddSeconds(120), state).Should().BeNull();
        var next = TotpUtils.GenerateTotpCode(Rfc6238Sha1SharedKeyBase32, now.AddSeconds(90));
        AuthenticatorReplay.Consume(Rfc6238Sha1SharedKeyBase32, next, now, state).Should().BeNull();
        AuthenticatorReplay.Consume(Rfc6238Sha1SharedKeyBase32, next, now.AddSeconds(30), state).Should().NotBeNull();
    }

    [Theory]
    [DataInlineUnit("")]
    [DataInlineUnit("corrupt")]
    [DataInlineUnit("37037036:0")]
    [DataInlineUnit("37037036:32")]
    [DataInlineUnit("37037037:1")]
    public void Authenticator_Should_Reject_Corrupt_State_And_Clock_Rollback(string marker)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_111_111_109);
        AuthenticatorReplay.Consume(Rfc6238Sha1SharedKeyBase32, "081804", now, null).Should().NotBeNull();
        var consume = () => AuthenticatorReplay.Consume(Rfc6238Sha1SharedKeyBase32, "081804", now, marker);
        consume.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Authenticator_Should_Report_An_Unavailable_Clock_Before_The_Epoch()
    {
        var consume = () => AuthenticatorReplay.Consume(Rfc6238Sha1SharedKeyBase32, "081804", DateTimeOffset.UnixEpoch.AddTicks(-1), null);
        consume.Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [DataInlineUnit(6, "081804")]
    [DataInlineUnit(7, "7081804")]
    [DataInlineUnit(8, "07081804")]
    public void TotpUtils_Should_Preserve_Digit_Width_At_Both_Maximum_Drift_Boundaries(int digits, string expected)
    {
        var timestamp = DateTimeOffset.FromUnixTimeSeconds(1_111_111_109);
        TotpUtils.GenerateTotpCode(Rfc6238Sha1SharedKeyBase32, timestamp, digits).Should().Be(expected);
        TotpUtils.VerifyTotpCode(Rfc6238Sha1SharedKeyBase32, expected, timestamp.AddSeconds(300), 10, digits).Should().BeTrue();
        TotpUtils.VerifyTotpCode(Rfc6238Sha1SharedKeyBase32, expected, timestamp.AddSeconds(-300), 10, digits).Should().BeTrue();
    }

    // RFC 6238 Appendix B publishes these exact timestamps and eight-digit HMAC-SHA1 results
    // for a 30-second time step and Unix epoch T0.
    [Theory]
    [DataInlineUnit(59, "94287082")]
    [DataInlineUnit(1_111_111_109, "07081804")]
    [DataInlineUnit(1_111_111_111, "14050471")]
    [DataInlineUnit(1_234_567_890, "89005924")]
    [DataInlineUnit(2_000_000_000, "69279037")]
    [DataInlineUnit(20_000_000_000, "65353130")]
    public void TotpUtils_Should_Match_Rfc6238_Sha1_Test_Vectors(long unixTimeSeconds, string expected)
    {
        var timestamp = DateTimeOffset.FromUnixTimeSeconds(unixTimeSeconds);

        var code = TotpUtils.GenerateTotpCode(Rfc6238Sha1SharedKeyBase32, timestamp, digits: 8);

        code.Should().Be(expected);
        TotpUtils.VerifyTotpCode(Rfc6238Sha1SharedKeyBase32, expected, timestamp, allowedTimeStepDrift: 0, digits: 8).Should().BeTrue();
    }

    // This is a derived boundary test, not an Appendix B vector: 59 and 60 seconds fall in adjacent
    // 30-second counters, so drift 1 accepts the previous code while drift 0 rejects it.
    [Fact]
    public void TotpUtils_Should_Verify_Only_Within_Configured_TimeStep_Drift()
    {
        var generatedAt = DateTimeOffset.FromUnixTimeSeconds(59);
        var nextTimeStep = DateTimeOffset.FromUnixTimeSeconds(60);
        var code = TotpUtils.GenerateTotpCode(Rfc6238Sha1SharedKeyBase32, generatedAt, digits: 8);

        TotpUtils.VerifyTotpCode(Rfc6238Sha1SharedKeyBase32, code, nextTimeStep, allowedTimeStepDrift: 1, digits: 8).Should().BeTrue();
        TotpUtils.VerifyTotpCode(Rfc6238Sha1SharedKeyBase32, code, nextTimeStep, allowedTimeStepDrift: 0, digits: 8).Should().BeFalse();
    }

    [Fact]
    public void TotpUtils_Should_Generate_And_Verify_Six_Digit_Code_By_Default()
    {
        var timestamp = DateTimeOffset.FromUnixTimeSeconds(1_234_567_890);

        var code = TotpUtils.GenerateTotpCode(Rfc6238Sha1SharedKeyBase32, timestamp);

        code.Should().HaveLength(6);
        code.All(char.IsAsciiDigit).Should().BeTrue();
        TotpUtils.VerifyTotpCode(Rfc6238Sha1SharedKeyBase32, code, timestamp).Should().BeTrue();
    }

    [Theory]
    [DataInlineUnit("12345")]
    [DataInlineUnit("1234567")]
    [DataInlineUnit("12345a")]
    [DataInlineUnit("abcdef")]
    public void TotpUtils_Should_Reject_Invalid_Code_Length_Or_Non_Digit_Characters(string invalidCode)
    {
        var timestamp = DateTimeOffset.FromUnixTimeSeconds(1_234_567_890);

        TotpUtils.VerifyTotpCode(Rfc6238Sha1SharedKeyBase32, invalidCode, timestamp).Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit(5)]
    [DataInlineUnit(9)]
    public void TotpUtils_Should_Throw_When_Digits_Outside_Supported_Range(int invalidDigits)
    {
        var timestamp = DateTimeOffset.FromUnixTimeSeconds(1_234_567_890);

        var generate = () => TotpUtils.GenerateTotpCode(Rfc6238Sha1SharedKeyBase32, timestamp, digits: invalidDigits);
        var verify = () => TotpUtils.VerifyTotpCode(Rfc6238Sha1SharedKeyBase32, "123456", timestamp, digits: invalidDigits);

        generate.Should().Throw<ArgumentOutOfRangeException>();
        verify.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [DataInlineUnit(-1)]
    [DataInlineUnit(11)]
    public void TotpUtils_Should_Throw_When_AllowedTimeStepDrift_Is_Out_Of_Range(int invalidDrift)
    {
        var timestamp = DateTimeOffset.FromUnixTimeSeconds(1_234_567_890);

        var verify = () => TotpUtils.VerifyTotpCode(Rfc6238Sha1SharedKeyBase32, "123456", timestamp, allowedTimeStepDrift: invalidDrift);

        verify.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [DataInlineUnit("")]
    [DataInlineUnit("JBSWY3DPEHPK3PXP")]
    public void TotpUtils_Should_Throw_When_SharedKey_Is_Too_Short(string key)
    {
        var timestamp = DateTimeOffset.FromUnixTimeSeconds(1_234_567_890);

        var generate = () => TotpUtils.GenerateTotpCode(key, timestamp);
        var verify = () => TotpUtils.VerifyTotpCode(key, "123456", timestamp);

        generate.Should().Throw<FormatException>();
        verify.Should().Throw<FormatException>();
    }

    [Fact]
    public void TotpUtils_Should_Throw_When_Timestamp_Precedes_Unix_Epoch()
    {
        var preEpoch = DateTimeOffset.UnixEpoch.AddSeconds(-1);

        var generate = () => TotpUtils.GenerateTotpCode(Rfc6238Sha1SharedKeyBase32, preEpoch);
        var verify = () => TotpUtils.VerifyTotpCode(Rfc6238Sha1SharedKeyBase32, "123456", preEpoch);

        generate.Should().Throw<ArgumentOutOfRangeException>();
        verify.Should().Throw<ArgumentOutOfRangeException>();
    }
}
