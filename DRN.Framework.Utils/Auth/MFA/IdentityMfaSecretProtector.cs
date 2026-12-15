using System.Buffers;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Blake3;
using DRN.Framework.Utils.Data.Encryption;
using DRN.Framework.Utils.Data.Hashing;

namespace DRN.Framework.Utils.Auth.MFA;

public interface IIdentityMfaSecretProtector
{
    internal const int MaxRecoveryCodeLength = 64;

    string ProtectAuthenticatorKey(string userId, string key);
    string UnprotectAuthenticatorKey(string userId, string storedValue);
    IReadOnlyList<string> ProtectRecoveryCodes(string userId, IEnumerable<string> recoveryCodes, CancellationToken cancellationToken = default);
    int FindMatchingRecoveryCodeIndex(string userId, ReadOnlySpan<string> storedHashes, string code, CancellationToken cancellationToken = default);
    bool IsProtectedAuthenticatorKey(string? storedValue);
    bool IsProtectedRecoveryCode(string? storedValue);
}

[Singleton<IIdentityMfaSecretProtector>]
public sealed class DrnIdentityMfaSecretProtector : IIdentityMfaSecretProtector, IDisposable
{
    private const string ProtectedKeyPrefix = "ae1:";
    private const string RecoveryHashPrefix = "mac1:";
    private const string VersionedKeyPrefix = "ae2:";
    private const string VersionedRecoveryPrefix = "mac2:";
    private const int MaxKeyIdLength = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int RecoveryMacSize = SecretKey32.KeyLength;
    private const string AuthenticatorKeyContext = "DRN.Framework.Utils IdentityMfaSecretProtector AuthenticatorKey v1";
    private const string RecoveryCodeKeyContext = "DRN.Framework.Utils IdentityMfaSecretProtector RecoveryCode v1";

    private sealed class KeyVersion(IAppSecuritySettings settings, string id) : IDisposable
    {
        internal string AuthenticatorPrefix { get; } = id.Length == 0 ? ProtectedKeyPrefix : $"{VersionedKeyPrefix}{id}:";
        internal string RecoveryPrefix { get; } = id.Length == 0 ? RecoveryHashPrefix : $"{VersionedRecoveryPrefix}{id}:";
        internal Lazy<AesGcm> Cipher { get; } = new(() => settings.CreateAesGcm(Context(AuthenticatorKeyContext, id)));
        internal Lazy<SecretKey32> Mac { get; } = new(() => DeriveRecoveryCodeKey(settings, Context(RecoveryCodeKeyContext, id)));

        private static string Context(string original, string version) => version.Length == 0 ? original : $"{original} v2:{version}";

        private static SecretKey32 DeriveRecoveryCodeKey(IAppSecuritySettings securitySettings, string context)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(securitySettings.AppHashKey);
            var keyMaterial = Encoding.UTF8.GetBytes(securitySettings.AppHashKey);
            try
            {
                return Blake3KeyDerivation.Derive32ByteKey(keyMaterial, context);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(keyMaterial);
            }
        }

        public void Dispose()
        {
            if (Cipher.IsValueCreated) Cipher.Value.Dispose();
            if (Mac.IsValueCreated) Mac.Value.Dispose();
        }
    }

    private readonly Dictionary<string, KeyVersion> _versions = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, KeyVersion>.AlternateLookup<ReadOnlySpan<char>> _versionsById;
    private readonly KeyVersion _active;
    private readonly Lock _disposeLock = new();
    private int _disposed;

    public DrnIdentityMfaSecretProtector(IAppSecuritySettings securitySettings) : this(securitySettings, new DrnAppFeatures())
    {
        if (securitySettings is AppSecuritySettings { HasMfaKeyConfiguration: true })
            throw ExceptionFor.Configuration("Register the configured DrnAppFeatures alongside IAppSecuritySettings for MFA key rotation.");
    }

    public DrnIdentityMfaSecretProtector(IAppSecuritySettings securitySettings, DrnAppFeatures features)
    {
        ArgumentNullException.ThrowIfNull(securitySettings);
        ArgumentNullException.ThrowIfNull(features);
        _versions.Add("", new KeyVersion(securitySettings, ""));
        foreach (var (id, seed) in features.MfaProtectionKeys)
        {
            if (id.Length is < 1 or > MaxKeyIdLength || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
                throw ExceptionFor.Configuration("Use 1 to 32 ASCII letters, digits, hyphens or underscores for each MFA key ID.");
            _versions.Add(id, new KeyVersion(PrivateSettings(seed), id));
        }
        if (!_versions.TryGetValue(features.ActiveMfaKeyId ?? "", out var active))
            throw ExceptionFor.Configuration("ActiveMfaKeyId must name an entry in MfaProtectionKeys.");
        _active = active;
        _versionsById = _versions.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    private static AppSecuritySettings PrivateSettings(string seed)
    {
        if (string.IsNullOrWhiteSpace(seed))
            throw ExceptionFor.Configuration("Each MFA protection key requires a private seed.");
        var settings = new AppSecuritySettings(new DrnAppFeatures { SeedKey = seed });
        settings.RequirePrivateSeed();
        return settings;
    }

    public bool IsProtectedAuthenticatorKey(string? storedValue) => storedValue != null && FindAuthenticatorVersion(storedValue) != null;

    private KeyVersion? FindAuthenticatorVersion(string storedValue) =>
        FindVersion(storedValue, ProtectedKeyPrefix, VersionedKeyPrefix);

    private KeyVersion? FindVersion(string storedValue, string legacyPrefix, string versionedPrefix)
    {
        if (storedValue.StartsWith(legacyPrefix, StringComparison.Ordinal)) return _versions[""];
        if (!storedValue.StartsWith(versionedPrefix, StringComparison.Ordinal)) return null;

        var remainder = storedValue.AsSpan(versionedPrefix.Length);
        var separator = remainder[..Math.Min(remainder.Length, MaxKeyIdLength + 1)].IndexOf(':');
        if (separator <= 0) return null;

        return _versionsById.TryGetValue(remainder[..separator], out var version) ? version : null;
    }

    public bool IsProtectedRecoveryCode(string? storedValue) =>
        storedValue != null && FindVersion(storedValue, RecoveryHashPrefix, VersionedRecoveryPrefix) is { } version &&
        IsRecoveryMac(storedValue, version.RecoveryPrefix);

    private static bool IsRecoveryMac(string? value, string prefix) =>
        value != null && value.Length == prefix.Length + Base64Url.GetEncodedLength(RecoveryMacSize) &&
        value.StartsWith(prefix, StringComparison.Ordinal) &&
        Base64Url.IsValid(value.AsSpan(prefix.Length), out var length) && length == RecoveryMacSize;

    public string ProtectAuthenticatorKey(string userId, string key)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(key);

        var plaintext = Encoding.UTF8.GetBytes(key);
        var associatedData = Encoding.UTF8.GetBytes(userId);
        var payload = new byte[NonceSize + TagSize + plaintext.Length];
        try
        {
            var nonce = payload.AsSpan(0, NonceSize);
            var tag = payload.AsSpan(NonceSize, TagSize);
            var ciphertext = payload.AsSpan(NonceSize + TagSize);

            RandomNumberGenerator.Fill(nonce);
            lock (_disposeLock)
            {
                ThrowIfDisposed();
                _active.Cipher.Value.Encrypt(nonce, plaintext.AsSpan(), ciphertext, tag, associatedData.AsSpan());
            }

            return _active.AuthenticatorPrefix + Base64Url.EncodeToString(payload);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(associatedData);
        }
    }

    public string UnprotectAuthenticatorKey(string userId, string storedValue)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(storedValue);

        var version = FindAuthenticatorVersion(storedValue);
        if (version == null)
            throw new CryptographicException("The authenticator key is unprotected or its key version is unavailable.");

        var encoded = storedValue.AsSpan(version.AuthenticatorPrefix.Length);
        byte[] payload;
        try
        {
            payload = Base64Url.DecodeFromChars(encoded);
        }
        catch (FormatException ex)
        {
            throw new CryptographicException("Protected authenticator key payload is malformed.", ex);
        }

        if (payload.Length < NonceSize + TagSize)
            throw new CryptographicException("Protected authenticator key payload is malformed.");

        var decoded = payload.AsSpan();
        var nonce = decoded[..NonceSize];
        var tag = decoded.Slice(NonceSize, TagSize);
        var ciphertext = decoded[(NonceSize + TagSize)..];
        var plaintext = new byte[ciphertext.Length];
        var associatedData = Encoding.UTF8.GetBytes(userId);
        try
        {
            lock (_disposeLock)
            {
                ThrowIfDisposed();
                version.Cipher.Value.Decrypt(nonce, ciphertext, tag, plaintext.AsSpan(), associatedData.AsSpan());
            }

            return Encoding.UTF8.GetString(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(associatedData);
        }
    }

    [SuppressMessage("SonarQube", "S3236",
        Justification = "Invalid collection entries must identify the public recoveryCodes parameter. CallerArgumentExpression would report the local variable code.")]
    public IReadOnlyList<string> ProtectRecoveryCodes(string userId, IEnumerable<string> recoveryCodes, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(recoveryCodes);

        using var enumerator = recoveryCodes.GetEnumerator();
        if (!enumerator.MoveNext())
            return [];

        Span<byte> key = stackalloc byte[SecretKey32.KeyLength];
        var userIdBytes = Encoding.UTF8.GetBytes(userId);
        Span<byte> mac = stackalloc byte[RecoveryMacSize];
        Span<char> encoded = stackalloc char[Base64Url.GetEncodedLength(RecoveryMacSize)];
        var prefix = _active.RecoveryPrefix;
        try
        {
            CopyRecoveryCodeKey(_active, key);
            List<string> protectedCodes = [];
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                var code = enumerator.Current;
                ArgumentException.ThrowIfNullOrEmpty(code, nameof(recoveryCodes));
                if (code.Length > IIdentityMfaSecretProtector.MaxRecoveryCodeLength)
                    throw new ArgumentException($"Recovery code length cannot exceed {IIdentityMfaSecretProtector.MaxRecoveryCodeLength} characters.", nameof(recoveryCodes));
                ComputeRecoveryCodeMac(key, userIdBytes, code, mac);
                var encodedLength = Base64Url.EncodeToChars(mac, encoded);
                protectedCodes.Add(string.Concat(prefix.AsSpan(), encoded[..encodedLength]));
            } while (enumerator.MoveNext());

            return protectedCodes;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(mac);
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(userIdBytes);
        }
    }

    public int FindMatchingRecoveryCodeIndex(string userId, ReadOnlySpan<string> storedHashes, string code, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        if (string.IsNullOrEmpty(code) || code.Length > IIdentityMfaSecretProtector.MaxRecoveryCodeLength || storedHashes.IsEmpty)
            return -1;

        Span<byte> key = stackalloc byte[SecretKey32.KeyLength];
        var userIdBytes = Encoding.UTF8.GetBytes(userId);
        Span<byte> expected = stackalloc byte[RecoveryMacSize];
        Span<byte> actual = stackalloc byte[RecoveryMacSize];
        try
        {
            var match = -1;
            foreach (var version in _versions.Values)
            {
                CopyRecoveryCodeKey(version, key);
                ComputeRecoveryCodeMac(key, userIdBytes, code, expected);
                for (var i = 0; i < storedHashes.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (IsMatchingRecoveryMac(storedHashes[i], version.RecoveryPrefix, expected, actual) && match < 0)
                        match = i;
                }
            }

            return match;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(actual);
            CryptographicOperations.ZeroMemory(expected);
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(userIdBytes);
        }
    }

    public void Dispose()
    {
        lock (_disposeLock)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            foreach (var version in _versions.Values) version.Dispose();
        }
    }

    private void CopyRecoveryCodeKey(KeyVersion version, Span<byte> destination)
    {
        lock (_disposeLock)
        {
            ThrowIfDisposed();
            version.Mac.Value.Span.CopyTo(destination);
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    private static void ComputeRecoveryCodeMac(ReadOnlySpan<byte> key, ReadOnlySpan<byte> userIdBytes, string code, Span<byte> destination)
    {
        Span<byte> lengthPrefix = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(lengthPrefix, userIdBytes.Length);
        // MaxRecoveryCodeLength (64) encodes to at most 195 UTF-8 bytes.
        Span<byte> codeBytes = stackalloc byte[256];
        try
        {
            var codeByteCount = Encoding.UTF8.GetBytes(code, codeBytes);
            using var hasher = Hasher.NewKeyed(key);
            hasher.Update(lengthPrefix);
            hasher.Update(userIdBytes);
            hasher.Update(codeBytes[..codeByteCount]);
            hasher.Finalize(destination);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(codeBytes);
        }
    }

    private static bool IsMatchingRecoveryMac(string? storedHash, string prefix, ReadOnlySpan<byte> expected, Span<byte> actual) =>
        IsRecoveryMac(storedHash, prefix) &&
        Base64Url.DecodeFromChars(storedHash.AsSpan(prefix.Length), actual, out _, out var bytesWritten) == OperationStatus.Done &&
        bytesWritten == expected.Length &&
        CryptographicOperations.FixedTimeEquals(actual, expected);
}
