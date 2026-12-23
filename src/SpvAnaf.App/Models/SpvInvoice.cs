namespace SpvAnaf.App.Models;

public class SpvInvoice
{
    public string Id { get; set; } = string.Empty;
    public string ExternalInvoiceId { get; set; } = string.Empty;
    public string MessageExternalId { get; set; } = string.Empty;
    public string MessageType { get; set; } = string.Empty;
    public string InvoiceTypeCode { get; set; } = string.Empty;
    public string DocumentLabel { get; set; } = string.Empty;
    public string InvoiceNumber { get; set; } = string.Empty;
    public string InvoiceSeries { get; set; } = string.Empty;
    public string IssueDate { get; set; } = string.Empty;
    public string DueDate { get; set; } = string.Empty;
    public string ReceivedAt { get; set; } = string.Empty;
    public string SupplierCif { get; set; } = string.Empty;
    public string SupplierName { get; set; } = string.Empty;
    public string SupplierAddress { get; set; } = string.Empty;
    public string BuyerCif { get; set; } = string.Empty;
    public string BuyerName { get; set; } = string.Empty;
    public string BuyerAddress { get; set; } = string.Empty;
    public string DownloadId { get; set; } = string.Empty;
    public string UploadId { get; set; } = string.Empty;
    public string ArchiveFileId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public bool Archived { get; set; }
    public string ArchivedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public decimal? TotalAmount { get; set; }
    public decimal? TaxExclusiveAmount { get; set; }
    public decimal? TaxAmount { get; set; }
    public string Currency { get; set; } = "RON";
    public bool HasArchive { get; set; }
    public bool HasPdf { get; set; }
    public bool HasXml { get; set; }
    public bool HasReceptionNote { get; set; }
    public bool DifferenceDetected { get; set; }
    public string DifferenceDetails { get; set; } = string.Empty;
    public string InternalInvoiceId { get; set; } = string.Empty;
    public string InternalMatchStatus { get; set; } = string.Empty;
    public string ArchiveSyncStatus { get; set; } = string.Empty;
    public string ArchiveSyncError { get; set; } = string.Empty;
    public int MessagesCount { get; set; }
    public int MessagesErrorCount { get; set; }
    public string Payload { get; set; } = string.Empty;
    public string XmlPath { get; set; } = string.Empty;
    public string PdfPath { get; set; } = string.Empty;
    public string ZipPath { get; set; } = string.Empty;
    public List<SpvInvoiceLine> Items { get; set; } = new();
}

public class SpvInvoiceLine
{
    public string LineId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public decimal? Quantity { get; set; }
    public string UnitCode { get; set; } = string.Empty;
    public decimal? UnitPrice { get; set; }
    public decimal? LineTotal { get; set; }
    public decimal? VatPercent { get; set; }
}
