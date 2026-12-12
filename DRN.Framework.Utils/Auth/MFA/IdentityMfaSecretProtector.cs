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
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int RecoveryMacSize = SecretKey32.KeyLength;
    private const int MaxRecoveryCodeLength = 64;
    private const string AuthenticatorKeyContext = "DRN.Framework.Utils IdentityMfaSecretProtector AuthenticatorKey v1";
    private const string RecoveryCodeKeyContext = "DRN.Framework.Utils IdentityMfaSecretProtector RecoveryCode v1";

    private readonly Lazy<AesGcm> _authenticatorCipher;
    private readonly Lazy<SecretKey32> _recoveryCodeKey;
    private readonly Lock _disposeLock = new();
    private int _disposed;

    public DrnIdentityMfaSecretProtector(IAppSecuritySettings securitySettings)
    {
        ArgumentNullException.ThrowIfNull(securitySettings);
        _authenticatorCipher = new Lazy<AesGcm>(() => securitySettings.CreateAesGcm(AuthenticatorKeyContext));
        _recoveryCodeKey = new Lazy<SecretKey32>(() => DeriveRecoveryCodeKey(securitySettings));
    }

    public bool IsProtectedAuthenticatorKey(string? storedValue) =>
        storedValue != null && storedValue.StartsWith(ProtectedKeyPrefix, StringComparison.Ordinal);

    public bool IsProtectedRecoveryCode(string? storedValue) => IsRecoveryMac(storedValue);

    private static bool IsRecoveryMac(string? value) =>
        value != null && value.Length == RecoveryHashPrefix.Length + Base64Url.GetEncodedLength(RecoveryMacSize) &&
        value.StartsWith(RecoveryHashPrefix, StringComparison.Ordinal) &&
        Base64Url.IsValid(value.AsSpan(RecoveryHashPrefix.Length), out var length) && length == RecoveryMacSize;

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
                _authenticatorCipher.Value.Encrypt(nonce, plaintext.AsSpan(), ciphertext, tag, associatedData.AsSpan());
            }

            return ProtectedKeyPrefix + Base64Url.EncodeToString(payload);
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

        if (!IsProtectedAuthenticatorKey(storedValue))
            return storedValue;

        var encoded = storedValue.AsSpan(ProtectedKeyPrefix.Length);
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
                _authenticatorCipher.Value.Decrypt(nonce, ciphertext, tag, plaintext.AsSpan(), associatedData.AsSpan());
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
        try
        {
            CopyRecoveryCodeKey(key);
            List<string> protectedCodes = [];
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                var code = enumerator.Current;
                ArgumentException.ThrowIfNullOrEmpty(code, nameof(recoveryCodes));
                if (code.Length > MaxRecoveryCodeLength)
                    throw new ArgumentException($"Recovery code length cannot exceed {MaxRecoveryCodeLength} characters.", nameof(recoveryCodes));
                ComputeRecoveryCodeMac(key, userIdBytes, code, mac);
                protectedCodes.Add(RecoveryHashPrefix + Base64Url.EncodeToString(mac));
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
        if (string.IsNullOrEmpty(code) || code.Length > MaxRecoveryCodeLength || storedHashes.IsEmpty)
            return -1;

        Span<byte> key = stackalloc byte[SecretKey32.KeyLength];
        var userIdBytes = Encoding.UTF8.GetBytes(userId);
        Span<byte> expected = stackalloc byte[RecoveryMacSize];
        Span<byte> actual = stackalloc byte[RecoveryMacSize];
        try
        {
            CopyRecoveryCodeKey(key);
            ComputeRecoveryCodeMac(key, userIdBytes, code, expected);

            var match = -1;
            for (var i = 0; i < storedHashes.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsMatchingRecoveryMac(storedHashes[i], expected, actual) && match < 0)
                    match = i;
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

            if (_authenticatorCipher.IsValueCreated)
                _authenticatorCipher.Value.Dispose();
            if (_recoveryCodeKey.IsValueCreated)
                _recoveryCodeKey.Value.Dispose();
        }
    }

    private void CopyRecoveryCodeKey(Span<byte> destination)
    {
        lock (_disposeLock)
        {
            ThrowIfDisposed();
            _recoveryCodeKey.Value.Span.CopyTo(destination);
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    private static SecretKey32 DeriveRecoveryCodeKey(IAppSecuritySettings securitySettings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(securitySettings.AppHashKey);
        var keyMaterial = Encoding.UTF8.GetBytes(securitySettings.AppHashKey);
        try
        {
            return Blake3KeyDerivation.Derive32ByteKey(keyMaterial, RecoveryCodeKeyContext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keyMaterial);
        }
    }

    private static void ComputeRecoveryCodeMac(ReadOnlySpan<byte> key, ReadOnlySpan<byte> userIdBytes, string code, Span<byte> destination)
    {
        var codeByteCount = Encoding.UTF8.GetByteCount(code);
        var framedPayload = new byte[sizeof(int) + userIdBytes.Length + codeByteCount];
        try
        {
            BinaryPrimitives.WriteInt32BigEndian(framedPayload, userIdBytes.Length);
            userIdBytes.CopyTo(framedPayload.AsSpan(sizeof(int)));
            Encoding.UTF8.GetBytes(code, framedPayload.AsSpan(sizeof(int) + userIdBytes.Length));
            using var hasher = Hasher.NewKeyed(key);
            hasher.Update(framedPayload.AsSpan());
            hasher.Finalize(destination);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(framedPayload);
        }
    }

    private static bool IsMatchingRecoveryMac(string? storedHash, ReadOnlySpan<byte> expected, Span<byte> actual) =>
        IsRecoveryMac(storedHash) &&
        Base64Url.DecodeFromChars(storedHash.AsSpan(RecoveryHashPrefix.Length), actual, out _, out var bytesWritten) == OperationStatus.Done &&
        bytesWritten == expected.Length &&
        CryptographicOperations.FixedTimeEquals(actual, expected);
}
