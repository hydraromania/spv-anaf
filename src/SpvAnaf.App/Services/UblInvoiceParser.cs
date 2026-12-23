using System.Globalization;
using System.Text.RegularExpressions;
using System.IO;
using System.Xml.Linq;

namespace SpvAnaf.App.Services;

public sealed class UblInvoiceParser
{
    private static readonly Regex NonDigits = new(@"\D+", RegexOptions.Compiled);

    public ParsedUblInvoice Parse(string xml)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xml);
        return Parse(XDocument.Parse(xml, LoadOptions.PreserveWhitespace));
    }

    public ParsedUblInvoice Parse(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return Parse(XDocument.Load(stream, LoadOptions.PreserveWhitespace));
    }

    public ParsedUblInvoice Parse(XDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var root = document.Root ?? throw new InvalidDataException("Documentul UBL nu are element rădăcină.");
        var isCreditNote = root.Name.LocalName.Equals("CreditNote", StringComparison.OrdinalIgnoreCase);
        var invoiceTypeCode = Value(root, isCreditNote ? "CreditNoteTypeCode" : "InvoiceTypeCode");
        var issueDate = DateValue(root, "IssueDate");
        var dueDate = DateValue(root, "DueDate");
        var id = Value(root, "ID");
        var (series, number) = SplitInvoiceNumber(id);

        var supplier = ParseParty(root, "AccountingSupplierParty");
        var buyer = ParseParty(root, "AccountingCustomerParty");
        var legalMonetaryTotal = root.ElementLocal("LegalMonetaryTotal");
        var taxTotal = root.ElementLocal("TaxTotal");
        var linesElementName = isCreditNote ? "CreditNoteLine" : "InvoiceLine";

        var result = new ParsedUblInvoice
        {
            Id = id,
            Series = series,
            Number = number,
            IssueDate = issueDate,
            DueDate = dueDate,
            Currency = Value(root, "DocumentCurrencyCode") is { Length: > 0 } currency ? currency : "RON",
            DocumentType = isCreditNote || invoiceTypeCode == "381" ? "CreditNote" : "Invoice",
            InvoiceTypeCode = invoiceTypeCode,
            Supplier = supplier,
            Buyer = buyer,
            TaxExclusiveAmount = Amount(legalMonetaryTotal, "TaxExclusiveAmount"),
            TaxInclusiveAmount = Amount(legalMonetaryTotal, "TaxInclusiveAmount"),
            PayableAmount = Amount(legalMonetaryTotal, "PayableAmount"),
            TaxAmount = Amount(taxTotal, "TaxAmount")
        };

        foreach (var line in root.Descendants().Where(element => element.Name.LocalName == linesElementName))
        {
            var quantityElement = line.ElementLocal("InvoicedQuantity") ?? line.ElementLocal("CreditedQuantity");
            var priceElement = line.ElementLocal("Price")?.ElementLocal("PriceAmount");
            var taxCategory = line.ElementLocal("Item")?.ElementLocal("ClassifiedTaxCategory")
                ?? line.ElementLocal("ClassifiedTaxCategory");

            result.Items.Add(new ParsedUblLine
            {
                Id = Value(line, "ID"),
                Name = Value(line, "Name") is { Length: > 0 } name ? name : Value(line, "Description"),
                Quantity = DecimalValue(quantityElement?.Value),
                UnitCode = quantityElement?.Attribute("unitCode")?.Value ?? string.Empty,
                UnitPrice = DecimalValue(priceElement?.Value),
                LineTotal = Amount(line, "LineExtensionAmount"),
                VatPercent = DecimalValue(taxCategory?.DescendantLocal("Percent")?.Value)
            });
        }

        return result;
    }

    private static ParsedUblParty ParseParty(XElement root, string containerName)
    {
        var party = root.ElementLocal(containerName)?.ElementLocal("Party");
        if (party is null)
            return new ParsedUblParty();

        var partyName = party.ElementLocal("PartyName")?.ElementLocal("Name");
        var registrationName = party.ElementLocal("RegistrationName");
        var cifValue = party.DescendantLocal("CompanyID")?.Value
            ?? party.ElementLocal("PartyIdentification")?.ElementLocal("ID")?.Value
            ?? party.DescendantLocal("ID")?.Value;
        var address = party.ElementLocal("PostalAddress");

        return new ParsedUblParty
        {
            Name = !string.IsNullOrWhiteSpace(partyName?.Value)
                ? partyName.Value.Trim()
                : registrationName?.Value.Trim() ?? string.Empty,
            Cif = NormalizeCif(cifValue),
            Address = new ParsedUblAddress
            {
                Street = Value(address, "StreetName") is { Length: > 0 } street ? street : string.Join(", ", AddressLines(address)),
                City = Value(address, "CityName") ?? string.Empty,
                PostalCode = Value(address, "PostalZone") ?? string.Empty,
                County = Value(address, "CountrySubentity") ?? string.Empty,
                Country = address?.ElementLocal("Country")?.ElementLocal("Name")?.Value
                    ?? address?.ElementLocal("Country")?.ElementLocal("ID")?.Value
                    ?? string.Empty
            }
        };
    }

    private static IEnumerable<string> AddressLines(XElement? address) =>
        address?.Descendants().Where(element => element.Name.LocalName == "AddressLine").Select(element => element.Value.Trim())
        ?? Enumerable.Empty<string>();

    private static string? Value(XElement? parent, string localName) =>
        parent?.ElementLocal(localName)?.Value.Trim();

    private static decimal? Amount(XElement? parent, string localName) =>
        DecimalValue(parent?.ElementLocal(localName)?.Value);

    private static decimal? DecimalValue(string? value) =>
        decimal.TryParse(value, NumberStyles.Number | NumberStyles.AllowCurrencySymbol, CultureInfo.InvariantCulture, out var result)
            ? result
            : null;

    private static DateTime? DateValue(XElement? parent, string localName)
    {
        var value = Value(parent, localName);
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var result)
            ? result
            : null;
    }

    private static (string Series, string Number) SplitInvoiceNumber(string? id)
    {
        var value = (id ?? string.Empty).Trim();
        if (value.Length == 0)
            return (string.Empty, string.Empty);

        var separator = value.LastIndexOfAny(new[] { ' ', '-', '/', '_' });
        if (separator <= 0 || separator == value.Length - 1)
            return (string.Empty, value);

        var series = value[..separator].Trim();
        var number = value[(separator + 1)..].Trim();
        return series.Any(char.IsLetter) ? (series, number) : (string.Empty, value);
    }

    private static string NormalizeCif(string? value)
    {
        var raw = value ?? string.Empty;
        var prefix = raw.Length >= 2 && raw.AsSpan(0, 2).Equals("RO", StringComparison.OrdinalIgnoreCase) ? "RO" : string.Empty;
        var digits = NonDigits.Replace(raw, string.Empty).TrimStart('0');
        return prefix + (digits.Length > 0 ? digits : raw);
    }
}

public sealed class ParsedUblInvoice
{
    public string Id { get; init; } = string.Empty;
    public string Series { get; init; } = string.Empty;
    public string Number { get; init; } = string.Empty;
    public DateTime? IssueDate { get; init; }
    public DateTime? DueDate { get; init; }
    public string Currency { get; init; } = "RON";
    public string DocumentType { get; init; } = "Invoice";
    public string InvoiceTypeCode { get; init; } = string.Empty;
    public ParsedUblParty Supplier { get; init; } = new();
    public ParsedUblParty Buyer { get; init; } = new();
    public decimal? TaxExclusiveAmount { get; init; }
    public decimal? TaxInclusiveAmount { get; init; }
    public decimal? PayableAmount { get; init; }
    public decimal? TaxAmount { get; init; }
    public List<ParsedUblLine> Items { get; init; } = new();
}

public sealed class ParsedUblParty
{
    public string Name { get; init; } = string.Empty;
    public string Cif { get; init; } = string.Empty;
    public ParsedUblAddress Address { get; init; } = new();
}

public sealed class ParsedUblAddress
{
    public string Street { get; init; } = string.Empty;
    public string City { get; init; } = string.Empty;
    public string PostalCode { get; init; } = string.Empty;
    public string County { get; init; } = string.Empty;
    public string Country { get; init; } = string.Empty;

    public override string ToString()
    {
        return string.Join(", ", new[] { Street, City, County, PostalCode, Country }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
    }
}

public sealed class ParsedUblLine
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public decimal? Quantity { get; init; }
    public string UnitCode { get; init; } = string.Empty;
    public decimal? UnitPrice { get; init; }
    public decimal? LineTotal { get; init; }
    public decimal? VatPercent { get; init; }
}

internal static class UblElementExtensions
{
    public static XElement? ElementLocal(this XElement? element, string localName) =>
        element?.Elements().FirstOrDefault(child => child.Name.LocalName == localName);

    public static XElement? DescendantLocal(this XElement? element, string localName) =>
        element?.Descendants().FirstOrDefault(child => child.Name.LocalName == localName);
}
