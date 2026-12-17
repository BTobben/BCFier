using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Bcfier.OpenBim.Revit2024
{
    // Only the connector's own, verified IFC exports. Cache metadata never overrides source identity.
    public sealed class NativeIfcCacheEntry
    {
        public string Key { get; set; }
        public string Path { get; set; }
        public string Sha256 { get; set; }
    }

    internal static class NativeIfcCache
    {
        internal static string Key(params string[] fields)
        {
            // Length-prefixed fields avoid identity collisions at separators.
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Concat(
                    fields.Select(f => (f ?? "").Length + ":" + (f ?? "")))))).Replace("-", "");
        }

        private static string Index(string root, string key) => System.IO.Path.Combine(root, "NativeIfcCache", key + ".json");

        private static bool ValidKey(string key) =>
            key != null && key.Length == 64 && key.All(Uri.IsHexDigit);

        private static bool InPackages(string root, string candidate)
        {
            if (string.IsNullOrEmpty(candidate)) return false;
            var packages = Path.GetFullPath(Path.Combine(root, "Packages")).TrimEnd(Path.DirectorySeparatorChar) +
                Path.DirectorySeparatorChar;
            return Path.GetFullPath(candidate).StartsWith(packages, StringComparison.OrdinalIgnoreCase) &&
                candidate.EndsWith(".ifc", StringComparison.OrdinalIgnoreCase);
        }

        internal static NativeIfcCacheEntry Read(string root, string key)
        {
            if (!ValidKey(key)) return null;
            try
            {
                var index = Index(root, key);
                if (!File.Exists(index)) return null;
                var entry = Json.Create().Deserialize<NativeIfcCacheEntry>(File.ReadAllText(index));
                return entry != null && entry.Key == key && InPackages(root, entry.Path) &&
                    File.Exists(entry.Path) && entry.Sha256 == IfcLinkSources.Digest(entry.Path) ? entry : null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                ex is ArgumentException || ex is InvalidOperationException || ex is NotSupportedException)
            { return null; }
        }

        internal static void Save(string root, string key, string path, string digest)
        {
            if (!ValidKey(key) || !InPackages(root, path) || !File.Exists(path) ||
                string.IsNullOrEmpty(digest) || digest != IfcLinkSources.Digest(path))
                throw new InvalidOperationException("Cannot register an unverified native IFC cache entry.");
            var file = Index(root, key);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, Json.Create().Serialize(new NativeIfcCacheEntry { Key = key, Path = path, Sha256 = digest }));
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
