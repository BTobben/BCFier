using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace Bcfier.OpenBim.Revit2024
{
    internal sealed class BcfView
    {
        internal string Name;
        internal string[] Guids;
        internal bool FromVisibility;
        public override string ToString() => Name + " (" + Guids.Length + " references)";
    }

    internal sealed class BcfTopic
    {
        internal string Guid, Title, Status, Description;
        internal List<BcfView> Views = new List<BcfView>();
        public override string ToString() => "[" + Status + "] " + Title;
    }

    internal static class BcfArchive
    {
        internal static List<BcfTopic> Read(string path)
        {
            var topics = new List<BcfTopic>();
            using (var zip = ZipFile.OpenRead(path))
            {
                if (zip.Entries.Count > 20000) throw new InvalidDataException("Too many BCF entries.");
                var entries = zip.Entries.ToDictionary(e => e.FullName.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase);
                long totalXml = 0;
                foreach (var kv in entries.Where(e => e.Key.EndsWith("/markup.bcf", StringComparison.OrdinalIgnoreCase) ||
                    e.Key.Equals("markup.bcf", StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.Key))
                {
                    var markup = Xml(kv.Value, ref totalXml);
                    var topic = markup.Descendants().FirstOrDefault(e => e.Name.LocalName == "Topic");
                    if (topic == null) continue;
                    var record = new BcfTopic
                    {
                        Guid = Attr(topic, "Guid"),
                        Title = Child(topic, "Title") ?? "(untitled)",
                        Status = Attr(topic, "TopicStatus") ?? "Unknown",
                        Description = Child(topic, "Description") ?? ""
                    };
                    string dir = kv.Key.Substring(0, kv.Key.Length - "markup.bcf".Length);
                    // Scope to this topic folder. No ZIP content is extracted to disk.
                    foreach (var view in entries.Where(e => e.Key.StartsWith(dir, StringComparison.OrdinalIgnoreCase) &&
                        !e.Key.Substring(dir.Length).Contains("/") &&
                        e.Key.EndsWith(".bcfv", StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.Key))
                    {
                        var xml = Xml(view.Value, ref totalXml);
                        var ids = xml.Descendants().Where(e => e.Name.LocalName == "Selection")
                            .SelectMany(e => e.Descendants().Where(c => c.Name.LocalName == "Component"))
                            .Select(c => Attr(c, "IfcGuid")).Where(IfcIdentity.Valid).Distinct(StringComparer.Ordinal).ToArray();
                        bool fallback = false;
                        if (ids.Length == 0)
                        {
                            // Only use visible exceptions when DefaultVisibility=false; never
                            // treat the entire hidden-component list as a clash.
                            ids = xml.Descendants().Where(e => e.Name.LocalName == "Visibility" &&
                                string.Equals(Attr(e, "DefaultVisibility"), "false", StringComparison.OrdinalIgnoreCase))
                                .SelectMany(e => e.Descendants().Where(x => x.Name.LocalName == "Exceptions"))
                                .SelectMany(e => e.Descendants().Where(c => c.Name.LocalName == "Component"))
                                .Select(c => Attr(c, "IfcGuid")).Where(IfcIdentity.Valid).Distinct(StringComparer.Ordinal).ToArray();
                            fallback = ids.Length != 0;
                        }
                        record.Views.Add(new BcfView { Name = view.Key.Substring(dir.Length), Guids = ids, FromVisibility = fallback });
                    }
                    if (record.Views.Count == 0) record.Views.Add(new BcfView { Name = "(no viewpoint)", Guids = new string[0] });
                    topics.Add(record);
                }
            }
            if (topics.Count == 0) throw new InvalidDataException("No BCF topic markup found.");
            return topics;
        }

        private static string Attr(XElement x, string name) =>
            x.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;
        private static string Child(XElement x, string name) =>
            x.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;

        private static XDocument Xml(ZipArchiveEntry entry, ref long total)
        {
            if (entry.Length > 4 * 1024 * 1024 || (total += entry.Length) > 96 * 1024 * 1024)
                throw new InvalidDataException("BCF XML limits exceeded.");
            using (var stream = entry.Open())
            using (var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = 4 * 1024 * 1024, MaxCharactersFromEntities = 0
            })) return XDocument.Load(reader);
        }
    }
}
