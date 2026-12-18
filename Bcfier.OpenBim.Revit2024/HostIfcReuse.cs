using System;
using System.IO;

namespace Bcfier.OpenBim.Revit2024
{
    // No persistent index: a completed, same-session IFC may be copied only with a matching key.
    internal sealed class HostIfcReuse
    {
        private string key, path, digest;
        internal void Clear() { key = path = digest = null; }
        internal bool Register(string fingerprint, string file)
        {
            Clear();
            if (string.IsNullOrEmpty(fingerprint)) return false;
            try
            {
                if (!CompleteStep(file)) return false;
                digest = IfcLinkSources.Digest(file);
                path = file; key = fingerprint;
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
        internal bool TryCopy(string fingerprint, string target, out string sha)
        {
            sha = null;
            if (string.IsNullOrEmpty(fingerprint) || fingerprint != key || path == null) return false;
            bool copied = false;
            try
            {
                if (!CompleteStep(path) || IfcLinkSources.Digest(path) != digest) { Clear(); return false; }
                File.Copy(path, target, false); copied = true;
                if (IfcLinkSources.Digest(target) != digest) { Clear(); return false; }
                sha = digest; return true;
            }
            catch (IOException) { Clear(); return false; }
            catch (UnauthorizedAccessException) { Clear(); return false; }
            finally { if (copied && sha == null) File.Delete(target); }
        }
        private static bool CompleteStep(string file)
        {
            using (var stream = File.OpenRead(file))
            {
                if (stream.Length < 32) return false;
                var head = new byte[(int)Math.Min(64, stream.Length)];
                if (stream.Read(head, 0, head.Length) != head.Length ||
                    !System.Text.Encoding.UTF8.GetString(head).TrimStart('\ufeff', ' ', '\r', '\n', '\t').StartsWith("ISO-10303-21;", StringComparison.Ordinal)) return false;
                var tail = new byte[(int)Math.Min(256, stream.Length)];
                stream.Seek(-tail.Length, SeekOrigin.End);
                return stream.Read(tail, 0, tail.Length) == tail.Length &&
                    System.Text.Encoding.UTF8.GetString(tail).TrimEnd().EndsWith("END-ISO-10303-21;", StringComparison.Ordinal);
            }
        }
    }
}
