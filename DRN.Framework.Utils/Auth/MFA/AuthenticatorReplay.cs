using System.Globalization;

namespace DRN.Framework.Utils.Auth.MFA;

internal static class AuthenticatorReplay
{
    internal const string Provider = IdentityFactorTokens.Provider;
    internal const string Name = "AuthenticatorSteps";
    private const int Drift = 2;
    private const int Width = 2 * Drift + 1;
    private const int Window = (1 << Width) - 1;

    // Bit zero represents the oldest step in Identity's five-step window. Shift spent
    // steps as time advances. Never reopen a discarded window after clock rollback.
    internal static string? Consume(string key, string code, DateTimeOffset now, string? previous)
    {
        // Only a rejected code returns null. An unavailable verifier must abort the attempt without charging a guess.
        if (now < DateTimeOffset.UnixEpoch)
            throw new InvalidOperationException("The authenticator clock precedes the Unix epoch.");

        var step = now.ToUnixTimeSeconds() / TotpUtils.DefaultTimeStepSeconds;
        var spent = 0;
        if (previous != null)
        {
            var separator = previous.IndexOf(':');
            if (separator <= 0 ||
                !long.TryParse(previous.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out var last) ||
                !int.TryParse(previous.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out spent) ||
                spent is <= 0 or > Window)
                throw new InvalidOperationException("The authenticator replay marker is invalid.");
            if (last > step)
                throw new InvalidOperationException("The authenticator clock is behind the recorded verification step.");

            spent = step - last >= Width ? 0 : spent >> (int)(step - last);
        }

        var matches = TotpUtils.MatchingSteps(key, code, step, Drift);

        // Six digits can collide. Consume every match and reject any overlap.
        return matches == 0 || (matches & spent) != 0
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"{step}:{spent | matches}");
    }
}
