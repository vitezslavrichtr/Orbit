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
                Encoding.UTF8.GetBytes(plaintextValue), optionalEntropy: null, DataProtectionScope.CurrentUser);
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

            try
            {
                var protectedBytes = Convert.FromBase64String(base64);
                var plainBytes = ProtectedData.Unprotect(protectedBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plainBytes);
            }
            catch (CryptographicException)
            {
                // Secret was encrypted by a different user/machine or is corrupted; treat as absent.
                return null;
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
