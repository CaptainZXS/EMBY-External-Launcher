using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EmbyLauncher.Core.Models;

namespace EmbyLauncher.Core.Services;

/// <summary>
/// Centralized Windows DPAPI protection for launcher credentials.
/// CurrentUser scope is used so only the Windows user who created the secret
/// can decrypt it; encrypted files are useless when copied to another account
/// or machine. The v2 envelope is magic-tagged and versioned so old raw-DPAPI
/// stores can be migrated without guessing.
/// </summary>
public sealed class CredentialProtectionService
{
    private static readonly byte[] V1Entropy = Encoding.UTF8.GetBytes("EmbyExternalLauncher.v1");
    private static readonly byte[] V2Entropy = Encoding.UTF8.GetBytes("EmbyLauncher.Credentials.v2");
    private static readonly byte[] V2Magic = Encoding.ASCII.GetBytes("E2EL-CRED-V2\n");
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    public string ProtectionDescription => "Windows DPAPI (CurrentUser), envelope v2";
    public string? LastError { get; private set; }

    public byte[] Protect(byte[] plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        var protectedBytes = ProtectedData.Protect(plaintext, V2Entropy, DataProtectionScope.CurrentUser);
        var result = new byte[V2Magic.Length + protectedBytes.Length];
        Buffer.BlockCopy(V2Magic, 0, result, 0, V2Magic.Length);
        Buffer.BlockCopy(protectedBytes, 0, result, V2Magic.Length, protectedBytes.Length);
        return result;
    }

    public byte[] Unprotect(byte[] stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        if (stored.Length > V2Magic.Length && stored.AsSpan(0, V2Magic.Length).SequenceEqual(V2Magic))
        {
            return ProtectedData.Unprotect(stored[V2Magic.Length..], V2Entropy, DataProtectionScope.CurrentUser);
        }
        // Pre-v2 stores were raw DPAPI blobs using the original application entropy.
        return ProtectedData.Unprotect(stored, V1Entropy, DataProtectionScope.CurrentUser);
    }

    public bool TryLoad(string path, out Dictionary<string, CredentialBundle> data, out string? error,
        out bool fileMissing)
    {
        data = new Dictionary<string, CredentialBundle>(StringComparer.Ordinal);
        error = null;
        fileMissing = !File.Exists(path);
        if (fileMissing)
        {
            LastError = null;
            return true;
        }

        try
        {
            var stored = File.ReadAllBytes(path);
            var plain = Unprotect(stored);
            var json = Encoding.UTF8.GetString(plain);
            var loaded = JsonSerializer.Deserialize<Dictionary<string, CredentialBundle>>(json, JsonOptions);
            if (loaded is null)
                throw new InvalidDataException("The decrypted credential store was empty or invalid.");
            data = new Dictionary<string, CredentialBundle>(loaded, StringComparer.Ordinal);
            LastError = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            LastError = error;
            return false;
        }
    }

    public PersistenceResult Save(string path, IReadOnlyDictionary<string, CredentialBundle> data)
    {
        try
        {
            var json = JsonSerializer.Serialize(data, JsonOptions);
            var stored = Protect(Encoding.UTF8.GetBytes(json));
            AtomicFile.WriteAllBytes(path, stored);
            LastError = null;
            return PersistenceResult.Ok(path);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return PersistenceResult.Fail("Could not encrypt or write credential store: " + ex.Message, path);
        }
    }
}
