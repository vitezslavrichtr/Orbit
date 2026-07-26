using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Orbit.Security;

/// <summary>
/// Encrypts secrets (API keys, session tokens) at rest using Windows DPAPI, scoped to
/// the current Windows user account. Secrets are never written in plaintext, never
/// logged, and never appear in source code. Each secret is encrypted individually.
/// </summary>
public sealed class SecretVault
{
    private readonly string _filePath;
    private readonly object _lock = new();

    // App-specific DPAPI entropy. DPAPI CurrentUser scope already limits decryption to the same
    // Windows user, but with NO entropy the blob is recoverable by a completely generic
    // ProtectedData.Unprotect(bytes, null, CurrentUser) call — exactly what commodity
    // credential-stealer malware does when it sweeps a machine for DPAPI blobs. Mixing in this
    // fixed, app-specific value means such a blind sweep fails; an attacker now has to know this
    // constant (i.e. specifically target Orbit) to decrypt. Defense-in-depth only, but cheap.
    // Never change this value — doing so would orphan every already-stored secret.
    private static readonly byte[] Entropy =
        Encoding.UTF8.GetBytes("Orbit.SecretVault.v1/6b1f2c9a-e0d4-4a7b-9c3e-2f8a1d5b7e04");

    public SecretVault(string? filePath = null)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Orbit");
        Directory.CreateDirectory(dir);
        _filePath = filePath ?? Path.Combine(dir, "secrets.dat");
    }

    [SupportedOSPlatform("windows")]
    public void SetSecret(string key, string plaintextValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(plaintextValue);

        lock (_lock)
        {
            var store = ReadStore();
            var protectedBytes = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(plaintextValue), Entropy, DataProtectionScope.CurrentUser);
            store[key] = Convert.ToBase64String(protectedBytes);
            WriteStore(store);
        }
    }

    [SupportedOSPlatform("windows")]
    public string? GetSecret(string key)
    {
        lock (_lock)
        {
            var store = ReadStore();
            if (!store.TryGetValue(key, out var base64)) return null;

            byte[] protectedBytes;
            try { protectedBytes = Convert.FromBase64String(base64); }
            catch (FormatException) { return null; }

            try
            {
                var plainBytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plainBytes);
            }
            catch (CryptographicException)
            {
                // Fall back to the pre-entropy format: secrets written by an older build used null
                // entropy. If that succeeds, transparently re-encrypt this entry with entropy so the
                // whole vault migrates to the hardened format the first time each secret is read.
                try
                {
                    var plainBytes = ProtectedData.Unprotect(protectedBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);
                    var value = Encoding.UTF8.GetString(plainBytes);
                    store[key] = Convert.ToBase64String(ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser));
                    WriteStore(store);
                    return value;
                }
                catch (CryptographicException)
                {
                    // Encrypted by a different user/machine, or corrupted; treat as absent.
                    return null;
                }
            }
        }
    }

    public bool HasSecret(string key)
    {
        lock (_lock)
        {
            return ReadStore().ContainsKey(key);
        }
    }

    public void RemoveSecret(string key)
    {
        lock (_lock)
        {
            var store = ReadStore();
            if (store.Remove(key))
            {
                WriteStore(store);
            }
        }
    }

    /// <summary>Returns a masked preview (e.g. "sk_l...9f2a") safe to display in the UI.</summary>
    [SupportedOSPlatform("windows")]
    public string? GetMaskedPreview(string key)
    {
        var value = GetSecret(key);
        if (string.IsNullOrEmpty(value)) return null;
        if (value.Length <= 8) return new string('*', value.Length);
        return $"{value[..4]}...{value[^4..]}";
    }

    private Dictionary<string, string> ReadStore()
    {
        if (!File.Exists(_filePath)) return new Dictionary<string, string>();
        var json = File.ReadAllText(_filePath);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new Dictionary<string, string>();
    }

    private void WriteStore(Dictionary<string, string> store)
    {
        File.WriteAllText(_filePath, JsonSerializer.Serialize(store));
    }
}
