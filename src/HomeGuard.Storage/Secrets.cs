using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using HomeGuard.Core;

namespace HomeGuard.Storage;

public interface ISecretProtector { byte[] Protect(byte[] data); byte[] Unprotect(byte[] data); }

/// <summary>Windows DPAPI: şifre çözme anahtarı Windows kullanıcı hesabına bağlıdır, dosyada tutulmaz.</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiProtector : ISecretProtector
{
    private static readonly byte[] Entropy = "HomeGuard.Vault.v1"u8.ToArray();
    public byte[] Protect(byte[] data) => ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);
    public byte[] Unprotect(byte[] data) => ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);
}

public sealed class SecretVault(Database db, ISecretProtector protector, IAppLog log) : ISecretVault
{
    public void Set(string key, string? value)
    {
        using var c = db.Open();
        if (string.IsNullOrEmpty(value)) { c.Execute("DELETE FROM Secrets WHERE Key=@key", new { key }); return; }
        c.Execute("INSERT INTO Secrets VALUES(@key,@cipher) ON CONFLICT(Key) DO UPDATE SET Cipher=@cipher", new { key, cipher = protector.Protect(Encoding.UTF8.GetBytes(value)) });
    }
    public string? Get(string key)
    {
        using var c = db.Open();
        var cipher = c.QueryFirstOrDefault<byte[]>("SELECT Cipher FROM Secrets WHERE Key=@key", new { key });
        if (cipher is null) return null;
        try { return Encoding.UTF8.GetString(protector.Unprotect(cipher)); }
        catch (CryptographicException) { log.Warn($"Kasadaki kayıt açılamadı ({key}). Başka bir Windows hesabında şifrelenmiş olabilir; bilgi yeniden girilmeli."); return null; }
    }
    public void Remove(string prefix) { using var c = db.Open(); c.Execute("DELETE FROM Secrets WHERE substr(Key,1,@n)=@prefix", new { prefix, n = prefix.Length }); }
}
