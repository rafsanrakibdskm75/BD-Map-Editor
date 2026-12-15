using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// .bdmap custom format v1: a packed container (ZIP-based) holding
//   manifest.json  - format/editor version, created date, SHA-256 of map
//   map.json       - full map data (roads, prefabs, signs, triggers...)
//   assets/...     - every imported model file, so the map is portable
// Old plain-JSON .bdmap files still load (auto-detected).
public partial class Main
{
    const int BdmapFormatVersion = 1;

    static string Sha256Hex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    void WriteBdmap(string path)
    {
        string mapJson = Snapshot();
        byte[] mapBytes = Encoding.UTF8.GetBytes(mapJson);
        // recursive: includes textures_user/ custom textures (v2.14)
        var assetFiles = Directory.Exists(AssetsDir())
            ? Directory.GetFiles(AssetsDir(), "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(AssetsDir(), f).Replace('\\', '/'))
                .Where(f => !f.EndsWith(".import", StringComparison.OrdinalIgnoreCase)).ToList()
            : new List<string>();
        var manifest = new
        {
            format = "bdmap",
            formatVersion = BdmapFormatVersion,
            editor = "BD Map Editor",
            editorVersion = AppVersion,
            createdUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            mapSha256 = Sha256Hex(mapBytes),
            roads = _roads.Count,
            prefabs = _prefabs.Count,
            placedAssets = _placedAssets.Count,
            assets = assetFiles
        };
        using var fs = new FileStream(path, FileMode.Create);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        void AddEntry(string name, byte[] bytes)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            using var s = entry.Open();
            s.Write(bytes, 0, bytes.Length);
        }
        AddEntry("manifest.json", Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true })));
        AddEntry("map.json", mapBytes);
        foreach (var file in assetFiles)
            AddEntry("assets/" + file, File.ReadAllBytes(
                Path.Combine(AssetsDir(), file.Replace('/', Path.DirectorySeparatorChar))));
    }

    // Returns map JSON; extracts packed assets into the asset library.
    // Accepts new .bdmap pack and old plain-JSON .bdmap.
    string ReadBdmapOrJson(string path)
    {
        byte[] head = new byte[2];
        using (var fs = File.OpenRead(path))
            if (fs.Read(head, 0, 2) < 2 || head[0] != (byte)'P' || head[1] != (byte)'K')
                return File.ReadAllText(path); // old plain JSON format

        using var zip = ZipFile.OpenRead(path);
        var mapEntry = zip.GetEntry("map.json")
            ?? throw new InvalidDataException("Invalid .bdmap: map.json missing");
        byte[] mapBytes;
        using (var s = mapEntry.Open())
        using (var ms = new MemoryStream())
        {
            s.CopyTo(ms);
            mapBytes = ms.ToArray();
        }
        var manifestEntry = zip.GetEntry("manifest.json");
        if (manifestEntry != null)
        {
            using var s = manifestEntry.Open();
            using var doc = JsonDocument.Parse(s);
            var root = doc.RootElement;
            if (root.TryGetProperty("format", out var f) && f.GetString() != "bdmap")
                throw new InvalidDataException("Invalid .bdmap: wrong format tag");
            if (root.TryGetProperty("formatVersion", out var v) &&
                v.GetInt32() > BdmapFormatVersion)
                throw new InvalidDataException(
                    $".bdmap format v{v.GetInt32()} is newer than this editor supports (v{BdmapFormatVersion}). Update BD Map Editor.");
            if (root.TryGetProperty("mapSha256", out var h) &&
                !string.Equals(h.GetString(), Sha256Hex(mapBytes), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(".bdmap checksum mismatch - file corrupted.");
        }
        // ZIP/path-traversal protection: every asset entry must resolve
        // inside the asset library; ../, absolute and symlink entries
        // are rejected (counted + logged), never written outside.
        int extracted = 0, rejected = 0;
        foreach (var entry in zip.Entries)
        {
            string name = entry.FullName.Replace('\\', '/');
            if (name is "manifest.json" or "map.json") continue;
            if (!name.StartsWith("assets/"))
            {
                if (!name.EndsWith("/")) rejected++;
                continue;
            }
            string rel = name["assets/".Length..];
            if (string.IsNullOrEmpty(rel)) continue;
            string dest = SafeZipEntryDest(AssetsDir(), entry);
            // SafeZipEntryDest checks the full entry name; re-check the
            // assets-relative destination the same way.
            if (dest == null || dest == "")
            {
                rejected++;
                continue;
            }
            dest = Path.GetFullPath(Path.Combine(AssetsDir(),
                rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!PathInside(dest, Path.GetFullPath(AssetsDir())))
            {
                rejected++;
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            using var s = entry.Open();
            using var outFs = new FileStream(dest, FileMode.Create);
            s.CopyTo(outFs);
            extracted++;
        }
        if (rejected > 0)
            Log($"ZIP safety: {rejected} unsafe .bdmap entr" +
                $"{(rejected == 1 ? "y" : "ies")} rejected (traversal/absolute/symlink)");
        if (extracted > 0) ScanAssetLibrary();
        Log($"Loaded .bdmap pack {path} (assets extracted: {extracted})");
        return Encoding.UTF8.GetString(mapBytes);
    }

    void ExportBdmap(string path)
    {
        try
        {
            WriteBdmap(path);
            long kb = new FileInfo(path).Length / 1024;
            SetStatus($"Exported .bdmap custom format: {path} ({kb} KB, map + assets packed)");
            Log("Exported .bdmap " + path);
        }
        catch (Exception ex) { SetStatus(".bdmap export FAILED: " + ex.Message); }
    }
}
