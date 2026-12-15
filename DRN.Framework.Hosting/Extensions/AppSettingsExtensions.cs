using DRN.Framework.Hosting.Utils;
using DRN.Framework.SharedKernel;
using DRN.Framework.Utils.Data.Encodings;
using DRN.Framework.Utils.Data.Hashing;

namespace DRN.Framework.Hosting.Extensions;

public static class AppSettingsExtensions
{
    /// <summary>Returns a stable, application-specific HTTP cookie name.</summary>
    /// <param name="settings">Application settings that supply the name through <see cref="IAppSettings.GetAppSpecificName"/>.</param>
    /// <param name="purpose">A nonempty HTTP token such as <c>Preferences</c>.</param>
    /// <returns>The generated name if it is an HTTP token, otherwise an ASCII name derived from it.</returns>
    /// <exception cref="ArgumentNullException">The settings or purpose is null.</exception>
    /// <exception cref="ArgumentException">The purpose is empty or contains invalid token characters.</exception>
    /// <exception cref="ConfigurationException">The settings returned a blank name.</exception>
    public static string GetCookieName(this IAppSettings settings, string purpose)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(purpose);
        if (!HttpToken.IsValid(purpose))
            throw new ArgumentException("Use a nonempty HTTP token for the cookie purpose.", nameof(purpose));

        var name = settings.GetAppSpecificName(purpose);
        if (string.IsNullOrWhiteSpace(name))
            throw ExceptionFor.Configuration("GetAppSpecificName must return a nonblank cookie name.");

        // Hash the entire name so distinct Unicode application names retain their own cookies.
        return HttpToken.IsValid(name) ? name : $"_{purpose}.{name.Hash(HashAlgorithm.Sha256, ByteEncoding.Hex)}";
    }
}
