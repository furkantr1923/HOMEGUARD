using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using HomeGuard.Core;
using Microsoft.Data.Sqlite;

namespace HomeGuard.Storage;

public sealed record BackupManifest(string App, string Version, int Schema, DateTime CreatedAt, string Sha256, int Devices, int Rooms, int Rules);
public sealed record BackupFile(string Path, BackupManifest Manifest, long Size, bool Automatic);

/// <summary>Tek dosyalık yedek (.hgbak). Parolalar yedekte de DPAPI ile şifrelidir; başka bir Windows hesabında açılamaz ve yeniden girilmesi gerekir.</summary>
public sealed class BackupService(Database db, string folder, IAppLog log)
{
    public string Folder => folder;

    public BackupFile Create(string? target = null, bool automatic = false)
    {
        Directory.CreateDirectory(folder);
        target ??= Path.Combine(folder, $"HomeGuard-{(automatic ? "otomatik" : "yedek")}-{DateTime.Now:yyyy-MM-dd-HHmmss}.hgbak");
        var temp = Path.Combine(Path.GetTempPath(), $"hg-{Guid.NewGuid():N}.db");
        try
        {
            using (var source = db.Open())
            using (var copy = new SqliteConnection($"Data Source={temp};Pooling=False")) { copy.Open(); source.BackupDatabase(copy); copy.Execute("PRAGMA journal_mode=DELETE"); }
            using var c = db.Open();
            var manifest = new BackupManifest("HomeGuard", AppInfo.Version, db.SchemaVersion, DateTime.UtcNow, Hash(temp), c.ExecuteScalar<int>("SELECT COUNT(*) FROM Devices"), c.ExecuteScalar<int>("SELECT COUNT(*) FROM Rooms"), c.ExecuteScalar<int>("SELECT COUNT(*) FROM AutomationRules"));
            var part = target + ".part";
            using (var zip = ZipFile.Open(part, File.Exists(part) ? ZipArchiveMode.Update : ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(temp, "homeguard.db", CompressionLevel.Optimal);
                using var w = new StreamWriter(zip.CreateEntry("manifest.json").Open());
                w.Write(JsonSerializer.Serialize(manifest));
            }
            File.Move(part, target, true); // a half-written backup never carries the final name
            log.Info($"Yedek alındı: {Path.GetFileName(target)}");
            return new(target, manifest, new FileInfo(target).Length, automatic);
        }
        finally { File.Delete(temp); }
    }

    public IReadOnlyList<BackupFile> List()
    {
        if (!Directory.Exists(folder)) return [];
        var list = new List<BackupFile>();
        foreach (var f in Directory.GetFiles(folder, "*.hgbak"))
            try { list.Add(new(f, ReadManifest(f), new FileInfo(f).Length, Path.GetFileName(f).Contains("-otomatik-"))); }
            catch (Exception e) when (e is IOException or InvalidDataException or JsonException) { log.Warn($"Yedek okunamadı: {Path.GetFileName(f)}", e); }
        return [.. list.OrderByDescending(b => b.Manifest.CreatedAt)];
    }

    public static BackupManifest ReadManifest(string file)
    {
        using var zip = ZipFile.OpenRead(file);
        var entry = zip.GetEntry("manifest.json");
        if (entry is null || zip.GetEntry("homeguard.db") is null) throw new InvalidDataException(L.T("Bu dosya bir HomeGuard yedeği değil."));
        using var r = new StreamReader(entry.Open());
        return JsonSerializer.Deserialize<BackupManifest>(r.ReadToEnd()) is { App: "HomeGuard" } m ? m : throw new InvalidDataException(L.T("Bu dosya bir HomeGuard yedeği değil."));
    }

    /// <summary>Önce yedeği doğrular ve mevcut verinin kopyasını alır, sonra değiştirir. Hata olursa mevcut veri geri konur.</summary>
    public string Restore(string file)
    {
        BackupManifest manifest;
        try { manifest = ReadManifest(file); } catch (InvalidDataException e) { throw new InvalidDataException(L.T("Bu dosya bir HomeGuard yedeği değil."), e); }
        if (manifest.Schema > Migrations.All.Count) throw new InvalidDataException(L.T("Yedek daha yeni bir HomeGuard sürümüyle alınmış."));
        var temp = Path.Combine(Path.GetTempPath(), $"hg-{Guid.NewGuid():N}.db");
        try
        {
            using (var zip = ZipFile.OpenRead(file)) zip.GetEntry("homeguard.db")!.ExtractToFile(temp);
            if (Hash(temp) != manifest.Sha256) throw new InvalidDataException(L.T("Yedek dosyası bozulmuş; geri yüklenmedi."));
            using (var check = new SqliteConnection($"Data Source={temp};Mode=ReadOnly;Pooling=False")) { check.Open(); if (check.ExecuteScalar<string>("PRAGMA integrity_check") != "ok") throw new InvalidDataException(L.T("Yedek dosyası bozulmuş; geri yüklenmedi.")); }
            var safety = Create(Path.Combine(folder, $"HomeGuard-geri-yukleme-oncesi-{DateTime.Now:yyyy-MM-dd-HHmmss}.hgbak")).Path;
            using (var target = db.Open())
            using (var source = new SqliteConnection($"Data Source={temp};Pooling=False")) { source.Open(); source.BackupDatabase(target); } // the SQLite backup API replaces content atomically, even with other connections open
            SqliteConnection.ClearAllPools();
            _ = new Database(db.FilePath); // upgrade an older backup
            log.Info($"Yedek geri yüklendi: {Path.GetFileName(file)}");
            return safety;
        }
        finally { File.Delete(temp); }
    }

    public void Prune(int keep) { foreach (var old in List().Where(b => b.Automatic).Skip(Math.Max(1, keep))) File.Delete(old.Path); }
    private static string Hash(string file) { using var s = File.OpenRead(file); return Convert.ToHexString(SHA256.HashData(s)); }
}
