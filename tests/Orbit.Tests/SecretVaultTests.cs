using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Orbit.Security;

namespace Orbit.Tests;

/// <summary>
/// DPAPI-backed, so these run only on Windows (the app's only target). They pin the at-rest
/// behavior: secrets round-trip, and a secret written by the old pre-entropy build is still
/// readable and transparently re-encrypted with entropy on first read.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SecretVaultTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"orbit-vault-{Guid.NewGuid():N}.dat");

    public void Dispose()
    {
        try { File.Delete(_path); } catch (IOException) { /* temp */ }
    }

    [Fact]
    public void SetThenGet_RoundTripsTheSecret()
    {
        var vault = new SecretVault(_path);
        vault.SetSecret("k", "super-secret-token");

        Assert.Equal("super-secret-token", vault.GetSecret("k"));
        Assert.True(vault.HasSecret("k"));
    }

    [Fact]
    public void StoredValue_IsNotPlaintextOnDisk()
    {
        var vault = new SecretVault(_path);
        vault.SetSecret("k", "plaintext-should-not-appear");

        var onDisk = File.ReadAllText(_path);
        Assert.DoesNotContain("plaintext-should-not-appear", onDisk);
    }

    [Fact]
    public void RemoveSecret_MakesItAbsent()
    {
        var vault = new SecretVault(_path);
        vault.SetSecret("k", "v");
        vault.RemoveSecret("k");

        Assert.False(vault.HasSecret("k"));
        Assert.Null(vault.GetSecret("k"));
    }

    [Fact]
    public void LegacyNullEntropyBlob_IsStillReadable_AndMigratedToEntropyOnRead()
    {
        // Simulate a secret written by the pre-entropy build (optionalEntropy: null).
        var legacy = ProtectedData.Protect(
            Encoding.UTF8.GetBytes("legacy-value"), optionalEntropy: null, DataProtectionScope.CurrentUser);
        var store = new Dictionary<string, string> { ["k"] = Convert.ToBase64String(legacy) };
        File.WriteAllText(_path, JsonSerializer.Serialize(store));

        var vault = new SecretVault(_path);
        Assert.Equal("legacy-value", vault.GetSecret("k")); // read via the null-entropy fallback

        // After that read the entry must be re-encrypted WITH entropy: a generic null-entropy
        // unprotect (what a commodity DPAPI-blob sweep does) should now fail.
        var migrated = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_path))!;
        Assert.Throws<CryptographicException>(() =>
            ProtectedData.Unprotect(Convert.FromBase64String(migrated["k"]), optionalEntropy: null, DataProtectionScope.CurrentUser));
    }
}
