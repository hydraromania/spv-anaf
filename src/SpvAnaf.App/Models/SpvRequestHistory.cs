namespace SpvAnaf.App.Models;

/// <summary>
/// Istoricul unei solicitări SPV trimise (cerere, descărcare document).
/// </summary>
public sealed class SpvRequestHistory
{
    public string Id { get; set; } = string.Empty;              // id_solicitare de la ANAF
    public string TipCerere { get; set; } = string.Empty;       // ex: "Fisa Rol", "D300"
    public string CuiSauCnp { get; set; } = string.Empty;       // CUI sau CNP folosit la cerere
    public string An { get; set; } = string.Empty;
    public string Luna { get; set; } = string.Empty;
    public string LunaInceput { get; set; } = string.Empty;
    public string LunaSfarsit { get; set; } = string.Empty;
    public string Motiv { get; set; } = string.Empty;
    public string NumarInregistrare { get; set; } = string.Empty;
    public string CuiPui { get; set; } = string.Empty;
    public string DataTrimitere { get; set; } = string.Empty;   // timestamp local
    public string Status { get; set; } = "Trimisă";             // Trimisă / Eroare / Disponibilă în SPV / Descărcată
    public string LocalFilePath { get; set; } = string.Empty;   // calea fișierului descărcat local
    public string MessageId { get; set; } = string.Empty;       // ID mesaj SPV / recipisă asociată
    public string DataRaspuns { get; set; } = string.Empty;     // data primirii răspunsului în SPV
    public string Error { get; set; } = string.Empty;           // mesaj de eroare dacă e cazul
    public string RawResponse { get; set; } = string.Empty;     // răspuns complet ANAF (pentru debug)
}