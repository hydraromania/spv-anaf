namespace SpvAnaf.App.Models;

public class SpvMessage
{
    public string Id { get; set; } = string.Empty;
    public string ExternalMessageId { get; set; } = string.Empty;
    public string MessageDate { get; set; } = string.Empty;
    public string MessageType { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string SenderCif { get; set; } = string.Empty;
    public string ReceiverCif { get; set; } = string.Empty;
    public string DownloadId { get; set; } = string.Empty;
    public string UploadId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string NormalizedHash { get; set; } = string.Empty;
    public bool IsRead { get; set; }
    public bool DifferenceDetected { get; set; }
    public bool Archived { get; set; }
    public string ArchivedAt { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public string CreatedAt { get; set; } = string.Empty;
    public string UpdatedAt { get; set; } = string.Empty;
    public string DifferenceDetails { get; set; } = string.Empty;
}
