using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Bcfier.OpenBim.Revit2024
{
    // Per-user hints scoped to the saved host and link instance; always revalidate on use.
    internal static class SourceMappings
    {
        private static string FilePath(CoordinationPackage package, LinkRecord link)
        {
            if (string.IsNullOrWhiteSpace(package.HostDocumentPath)) return null;
            var key = package.HostIdentity + "|" + package.HostDocumentPath + "|" + link.InstanceUniqueId;
            using (var sha = SHA256.Create())
                return Path.Combine(LocalSettings.Root, "SourceMappings",
                    BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-", "") + ".txt");
        }

        internal static string Read(CoordinationPackage package, LinkRecord link)
        {
            try
            {
                var file = FilePath(package, link);
                return File.Exists(file) ? File.ReadAllText(file).Trim() : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        internal static void Save(CoordinationPackage package, LinkRecord link)
        {
            var file = FilePath(package, link);
            if (file == null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, link.SourcePath);
        }
    }
}
