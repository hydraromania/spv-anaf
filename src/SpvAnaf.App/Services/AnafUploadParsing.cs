using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace SpvAnaf.App.Services;

/// <summary>
/// Extrage index-ul de încărcare (index_incarcare / id_incarcare / id) din răspunsul de upload
/// ANAF (e-Transport și e-Factura), în format JSON sau XML, cât mai tolerant.
/// </summary>
public static class AnafUploadParsing
{
    public static (string Id, string Raw) Parse(string body)
    {
        var text = (body ?? string.Empty).Trim();
        if (text.Length == 0)
            return (string.Empty, text);

        if (text.StartsWith('<'))
        {
            try
            {
                var document = XDocument.Parse(text);
                var id = document.Root?.DescendantsAndSelf()
                    .SelectMany(element => element.Attributes())
                    .FirstOrDefault(attribute =>
                        (attribute.Name.LocalName is "index_incarcare" or "id_incarcare" or "id")
                        && !string.IsNullOrWhiteSpace(attribute.Value))?.Value.Trim();
                return (id ?? string.Empty, text);
            }
            catch (XmlException)
            {
                return (string.Empty, text);
            }
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in new[] { "index_incarcare", "id_incarcare", "id", "Id", "IdIncarcare" })
                {
                    if (!document.RootElement.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
                        continue;

                    var raw = value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
                    if (!string.IsNullOrWhiteSpace(raw))
                        return (raw.Trim(), text);
                }
            }
        }
        catch (JsonException)
        {
            // Răspuns text liber (ex. mesaj de eroare); păstrăm brutul, fără id.
        }

        return (string.Empty, text);
    }
}