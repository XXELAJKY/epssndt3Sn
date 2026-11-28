using System.Xml;
using System.Xml.Linq;

namespace StudySender.Core;

/// <summary>
/// Číta zoznam účastníkov vo formáte getae.xml (main / application-entities / entity / hcu / address).
/// Menné priestory sa ignorujú. ePACS má pri entite host a port, T3C ich nemá.
/// docreq a kontakty (gsm, email, person, GPS, ulica) sa nečítajú ani neukladajú.
/// </summary>
public static class GetAeXmlParser
{
    public static ParseResult Parse(byte[] xml)
    {
        using var ms = new MemoryStream(xml);
        return Parse(ms);
    }

    public static ParseResult Parse(Stream stream)
    {
        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(stream, settings);
            doc = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new ParticipantListException("Neplatné XML: " + ex.Message, ex);
        }

        var items = new List<ParsedParticipant>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int skipped = 0, duplicates = 0;

        foreach (var entity in doc.Descendants().Where(e => e.Name.LocalName == "entity"))
        {
            var ae = Attr(entity, "ae")?.Trim();
            if (!AeRules.IsValid(ae)) { skipped++; continue; }
            if (!seen.Add(ae!)) { duplicates++; continue; }

            var hcu = entity.Elements().FirstOrDefault(e => e.Name.LocalName == "hcu");
            var address = hcu?.Elements().FirstOrDefault(e => e.Name.LocalName == "address");

            var shortName = (Attr(entity, "name") ?? "").Trim();
            var name = (Attr(hcu, "name") ?? "").Trim();
            if (name.Length == 0) name = shortName;
            if (name.Length == 0) name = ae!;

            var host = Attr(entity, "host")?.Trim();
            if (string.IsNullOrEmpty(host)) host = null;
            int? port = int.TryParse(Attr(entity, "port"), out var p) && AeRules.IsValidPort(p) ? p : null;

            // Neprijíma: accept-assoc = no (entita) alebo accept = no (hcu).
            var accept = !IsNo(Attr(entity, "accept-assoc")) && !IsNo(Attr(hcu, "accept"));

            items.Add(new ParsedParticipant(ae!, name, shortName, (Attr(address, "city") ?? "").Trim(), host, port, accept));
        }

        return new ParseResult(items, skipped, duplicates);
    }

    private static bool IsNo(string? v) => string.Equals(v?.Trim(), "no", StringComparison.OrdinalIgnoreCase);

    private static string? Attr(XElement? e, string localName) =>
        e?.Attributes().FirstOrDefault(a => a.Name.LocalName == localName)?.Value;
}
