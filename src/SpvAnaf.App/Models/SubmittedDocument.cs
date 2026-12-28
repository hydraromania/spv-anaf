namespace SpvAnaf.App.Models;

/// <summary>Document PDF (declarație etc.) scanat pentru transmitere în ANAF SPV și urmărit până la recipisă.</summary>
public sealed class SubmittedDocument
{
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string DocumentType { get; set; } = string.Empty;    // ex: D112, D300, D100, D394, PDF
    public string DocumentDate { get; set; } = string.Empty;    // data detectată din PDF / fișier
    public string Cui { get; set; } = string.Empty;             // CUI/CIF detectat din XML înglobat sau nume fișier
    public bool IsValid { get; set; }
    public bool IsSigned { get; set; }
    public string ValidationDetails { get; set; } = string.Empty;
    public string SignatureDetails { get; set; } = string.Empty;
    public string Status { get; set; } = "Pregătit";            // Pregătit / Invalid / Nesemnat / Trimis / Eroare / Recipisă OK
    public string SentAt { get; set; } = string.Empty;
    public string ErrorReason { get; set; } = string.Empty;
    public string ReceiptId { get; set; } = string.Empty;       // ID mesaj SPV recipisă
    public string ReceiptText { get; set; } = string.Empty;     // detalii recipisă din SPV
    public string ReceiptFilePath { get; set; } = string.Empty; // calea locală a recipisei descărcate
}
