using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SpvAnaf.App.Services;

/// <summary>
/// Parser determinist pentru Fișa Rol / Fișa Sintetică Simplificată livrată de ANAF SPV (PDF).
/// Zero dependințe externe: decomprimă stream-urile /FlateDecode și citește pozițiile exacte (x, y)
/// ale operatorilor BT..ET, reconstituind coloanele oficiale ANAF (0..14), totalurile per impozit
/// ("Total impozit:"), totalul pe CUI ("Total cod fiscal:") și mișcările detaliate.
/// </summary>
public static class FisaRolPdfParser
{
    private static readonly Encoding Latin1 = Encoding.GetEncoding("ISO-8859-1");

    private static readonly Regex StreamRegex = new(
        @"stream\r?\n(.*?)\r?\nendstream", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex TextObjectRegex = new(
        @"\bBT\b(.*?)\bET\b", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex TmRegex = new(
        @"([-\d.]+)\s+([-\d.]+)\s+([-\d.]+)\s+([-\d.]+)\s+([-\d.]+)\s+([-\d.]+)\s+Tm", RegexOptions.Compiled);
    private static readonly Regex TjRegex = new(
        @"\(((?:[^()\\]|\\.)*)\)\s*Tj", RegexOptions.Compiled);
    private static readonly Regex FontRegex = new(
        @"/(\w+)\s+[\d.]+\s+Tf", RegexOptions.Compiled);
    // ANAF folosește conturi scurte: 1 (TVA), 628, 634, 9908, ..., deci acceptăm 1–4 cifre.
    private static readonly Regex AccountHeaderRegex = new(
        @"^(\d{1,4})\s{2,}(.+)$", RegexOptions.Compiled);
    private static readonly Regex CuiRegex = new(
        @"cui\s*:\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex EditDateRegex = new(
        @"(\d{2}/\d{2}/\d{4})(?:\s+(\d{2}[.:]\d{2}[.:]\d{2}))?", RegexOptions.Compiled);
    private static readonly Regex TotalCuiRegex = new(
        @"Total cod fiscal:\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MovementDocRegex = new(
        @"^(DEC\.?|REC\.?|I/|C_D/|C_C/|C-C/|S_C_C/|PCV|DEC\.IMP|DEC\.ACC)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly record struct PdfCell(double X, double Y, string Font, string Text);

    public sealed class Movement
    {
        public string AccountCode { get; set; } = "";
        public string NrCrt { get; set; } = "";
        public string Document { get; set; } = "";
        public string DocumentLabel => DescribeDocument(Document);
        public string Scadenta { get; set; } = "";
        public string DataPlatii { get; set; } = "";
        public string CtgSume { get; set; } = "";
        public decimal ObligatiePlata { get; set; }
        public decimal Neachitata { get; set; }
        public decimal Dobanda { get; set; }
        public decimal Penalitati { get; set; }
        public string IncasariAtribut { get; set; } = "";
        public decimal Incasari { get; set; }
        public decimal Creditat { get; set; }
        public decimal Diferenta { get; set; }
        public string Modul { get; set; } = "";
    }

    public sealed class Account
    {
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public decimal ObligatieTotala { get; set; }  // col 6 — Obligație de plată
        public decimal Neachitata { get; set; }       // col 7 — Obligație de plată neachitată (datorie reală)
        public decimal Dobanda { get; set; }          // col 8 — Dobândă calculată și neinstituită
        public decimal Penalitati { get; set; }       // col 9 — Penalități întârziere/nedecl. neinstituite
        public decimal Incasari { get; set; }         // col 11 — Încasări / stingeri
        public decimal Creditat { get; set; }         // col 12 — Sume de rambursat / rambursări
        public decimal Diferenta { get; set; }        // col 13 — Plăți în plus (surplus)
        public bool HasOfficialTotal { get; set; }
        public List<Movement> Movements { get; } = new();

        public decimal AccesoriiNeinstituite => Dobanda + Penalitati;
        public decimal TotalDeCompensat => Diferenta + Creditat;
        public bool IsDistribuire => Code == "9908" || Name.Contains("in curs de distribuire", StringComparison.OrdinalIgnoreCase);

        public string Status =>
            Neachitata > 0 && Diferenta > 0 ? "Restanță + Surplus" :
            Neachitata > 0 ? "Restanță (datorie)" :
            Diferenta > 0 ? "Plată în plus" :
            Creditat > 0 ? "De rambursat" :
            IsDistribuire ? "Cont distribuire" :
            "Fără datorii";

        // Proprietăți compatibile cu eventuale referințe
        public decimal Plati => Incasari;
        public decimal Datorii => Neachitata;
        public decimal Sold => TotalDeCompensat - Neachitata;
        public string Tip => Status;
    }

    public sealed class Analysis
    {
        public string SourceFile { get; set; } = "";
        public string SourceDate { get; set; } = "";
        public string CUI { get; set; } = "";
        public string DocumentTitle { get; set; } = "Fișa Sintetică Simplificată";
        public string EditatLa { get; set; } = "";
        public bool HasOfficialGrandTotal { get; set; }
        public bool IsSimplifiedFormat { get; set; }
        public List<Account> Accounts { get; } = new();
        public List<Movement> AllMovements { get; } = new();

        public decimal OfficialObligatii { get; set; }
        public decimal OfficialNeachitate { get; set; }
        public decimal OfficialDobanda { get; set; }
        public decimal OfficialPenalitati { get; set; }
        public decimal OfficialIncasari { get; set; }
        public decimal OfficialCreditat { get; set; }
        public decimal OfficialDiferenta { get; set; }

        public decimal TotalObligatii => HasOfficialGrandTotal ? OfficialObligatii : Accounts.Sum(a => a.ObligatieTotala);
        public decimal TotalDatorii => HasOfficialGrandTotal ? OfficialNeachitate : Accounts.Sum(a => a.Neachitata);
        public decimal TotalDobanda => HasOfficialGrandTotal ? OfficialDobanda : Accounts.Sum(a => a.Dobanda);
        public decimal TotalPenalitati => HasOfficialGrandTotal ? OfficialPenalitati : Accounts.Sum(a => a.Penalitati);
        public decimal TotalAccesorii => TotalDobanda + TotalPenalitati;
        public decimal TotalPlati => HasOfficialGrandTotal ? OfficialIncasari : Accounts.Sum(a => a.Incasari);
        public decimal TotalCreditat => HasOfficialGrandTotal ? OfficialCreditat : Accounts.Sum(a => a.Creditat);
        public decimal TotalDisponibil => HasOfficialGrandTotal ? OfficialDiferenta + OfficialCreditat : Accounts.Sum(a => a.TotalDeCompensat);

        public decimal DiferentaNeta => TotalDisponibil - TotalDatorii;
        public int ConturiCreditor => Accounts.Count(a => a.TotalDeCompensat > 0);
        public int ConturiDebitor => Accounts.Count(a => a.Neachitata > 0);
        public int PageCount { get; set; }
    }

    public static Analysis ParseFile(string pdfPath, string sourceDate = "")
    {
        var result = new Analysis
        {
            SourceFile = pdfPath,
            SourceDate = sourceDate
        };

        var data = File.ReadAllBytes(pdfPath);
        var latin = Latin1.GetString(data);
        var pageStreams = new List<List<PdfCell>>();

        foreach (Match stream in StreamRegex.Matches(latin))
        {
            var raw = Latin1.GetBytes(stream.Groups[1].Value.TrimEnd('\r', '\n'));
            if (raw.Length == 0) continue;

            byte[]? dec = null;
            foreach (var attempt in InflateAttempts(raw))
            {
                try { dec = attempt(); break; }
                catch { dec = null; }
            }
            if (dec == null || dec.Length < 40) continue;

            var content = Latin1.GetString(dec);
            if (!content.Contains("BT") || !content.Contains("Tm")) continue;

            var cells = ExtractCells(content);
            if (cells.Count > 10)
                pageStreams.Add(cells);
        }

        result.PageCount = pageStreams.Count;
        if (pageStreams.Count == 0)
            return result;

        var accountsByCode = new Dictionary<string, Account>(StringComparer.Ordinal);
        Account? currentAccount = null;

        foreach (var cells in pageStreams)
        {
            // Grupare pe rânduri Y (toleranță ~1pt, Math.Floor împiedică 513.05 vs 513.x să cadă în grupuri diferite)
            var rowGroups = cells
                .Where(c => !string.IsNullOrWhiteSpace(c.Text))
                .GroupBy(c => (int)Math.Round(c.Y / 2.0) * 2)
                .OrderByDescending(g => g.Key)
                .ToList();

            foreach (var group in rowGroups)
            {
                var cols = group.OrderBy(c => c.X).ToList();
                var line = string.Join(" ", cols.Select(c => c.Text.Trim()));

                // Footer: data editării & CUI (în layout ANAF footer-ul este la y ≈ 15pt; ultimul rând de date poate coborî până la y ≈ 28pt)
                if (group.Key < 22)
                {
                    if (string.IsNullOrEmpty(result.CUI))
                    {
                        var cuiMatch = CuiRegex.Match(line);
                        if (cuiMatch.Success) result.CUI = cuiMatch.Groups[1].Value;
                    }
                    if (string.IsNullOrEmpty(result.EditatLa))
                    {
                        var dtMatch = EditDateRegex.Match(line);
                        if (dtMatch.Success)
                            result.EditatLa = dtMatch.Groups[2].Success
                                ? $"{dtMatch.Groups[1].Value} {dtMatch.Groups[2].Value.Replace('.', ':')}"
                                : dtMatch.Groups[1].Value;
                    }
                    continue;
                }

                // Header de cont / obligație (ex: font F4: "628    Impozit pe veniturile...")
                if (cols[0].X < 40 && (cols[0].Font == "F4" || AccountHeaderRegex.IsMatch(cols[0].Text.Trim())))
                {
                    var headerText = cols[0].Text.Trim();
                    var m = AccountHeaderRegex.Match(headerText);
                    if (m.Success)
                    {
                        var code = m.Groups[1].Value;
                        var name = Regex.Replace(m.Groups[2].Value.Trim(), @"\s+", " ");
                        if (!accountsByCode.TryGetValue(code, out currentAccount))
                        {
                            currentAccount = new Account { Code = code, Name = name };
                            accountsByCode[code] = currentAccount;
                        }
                        result.IsSimplifiedFormat = true;
                        continue;
                    }
                }

                // Total oficial per impozit
                if (line.Contains("Total impozit:", StringComparison.OrdinalIgnoreCase))
                {
                    if (currentAccount is not null)
                    {
                        var nearby = rowGroups
                            .Where(g => Math.Abs(g.Key - group.Key) <= 2)
                            .SelectMany(g => g)
                            .Where(c => !c.Text.Contains("Total impozit:", StringComparison.OrdinalIgnoreCase));
                        ApplyTotals(currentAccount, nearby);
                        currentAccount.HasOfficialTotal = true;
                    }
                    continue;
                }

                // Total oficial cod fiscal (sfârșitul fișei)
                var totalCuiMatch = TotalCuiRegex.Match(line);
                if (totalCuiMatch.Success)
                {
                    if (string.IsNullOrEmpty(result.CUI))
                        result.CUI = totalCuiMatch.Groups[1].Value;

                    var nearby = rowGroups
                        .Where(g => Math.Abs(g.Key - group.Key) <= 2)
                        .SelectMany(g => g)
                        .Where(c => !c.Text.Contains("Total cod fiscal", StringComparison.OrdinalIgnoreCase));
                    ApplyGrandTotals(result, nearby);
                    result.HasOfficialGrandTotal = true;
                    continue;
                }

                // Rânduri de mișcări (DEC., I/, C_D/, C_C/, REC, PCV etc.)
                if (currentAccount is not null && cols.Count >= 4)
                {
                    var docCell = cols.FirstOrDefault(c => c.X >= 25 && c.X < 160 && MovementDocRegex.IsMatch(c.Text.Trim()));
                    if (docCell.Text is not null)
                    {
                        var mv = ParseMovement(currentAccount.Code, cols);
                        currentAccount.Movements.Add(mv);
                        result.AllMovements.Add(mv);
                    }
                }
            }
        }

        // Dacă PDF-ul nu avea "Total impozit:" explicit, fallback din mișcări
        foreach (var acc in accountsByCode.Values.OrderBy(a => a.Code, StringComparer.Ordinal))
        {
            if (!acc.HasOfficialTotal && acc.Movements.Count > 0)
            {
                acc.ObligatieTotala = acc.Movements.Sum(m => m.ObligatiePlata);
                acc.Neachitata = acc.Movements.Sum(m => m.Neachitata);
                acc.Dobanda = acc.Movements.Sum(m => m.Dobanda);
                acc.Penalitati = acc.Movements.Sum(m => m.Penalitati);
                acc.Incasari = acc.Movements.Where(m => m.Incasari > 0).Sum(m => m.Incasari);
                acc.Creditat = acc.Movements.Sum(m => m.Creditat);
                acc.Diferenta = acc.Movements.Sum(m => m.Diferenta);
            }
            result.Accounts.Add(acc);
        }

        return result;
    }

    public static string ExtractText(string pdfPath)
    {
        var analysis = ParseFile(pdfPath);
        var sb = new StringBuilder();
        sb.AppendLine($"{analysis.DocumentTitle} · CUI {analysis.CUI} · {analysis.EditatLa}");
        foreach (var a in analysis.Accounts)
            sb.AppendLine($"{a.Code} | {a.Name} | Oblig={a.ObligatieTotala} Neach={a.Neachitata} Dob={a.Dobanda} Pen={a.Penalitati} Inc={a.Incasari} Dif={a.Diferenta}");
        return sb.ToString();
    }

    public static Analysis Analyze(string rawText, string sourceFile = "", string sourceDate = "")
    {
        if (!string.IsNullOrWhiteSpace(sourceFile) && File.Exists(sourceFile))
            return ParseFile(sourceFile, sourceDate);
        return new Analysis { SourceFile = sourceFile, SourceDate = sourceDate };
    }

    private static List<PdfCell> ExtractCells(string content)
    {
        var cells = new List<PdfCell>();
        foreach (Match obj in TextObjectRegex.Matches(content))
        {
            var block = obj.Groups[1].Value;
            var tm = TmRegex.Match(block);
            var tj = TjRegex.Match(block);
            if (!tm.Success || !tj.Success) continue;

            if (!double.TryParse(tm.Groups[5].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
                !double.TryParse(tm.Groups[6].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
                continue;

            var fm = FontRegex.Match(block);
            var font = fm.Success ? fm.Groups[1].Value : "";
            var text = UnescapePdfString(tj.Groups[1].Value);
            if (text.Length > 0)
                cells.Add(new PdfCell(x, y, font, text));
        }
        return cells;
    }

    // Pozițiile X din layout-ul oficial ANAF (A4 landscape, 842pt lățime):
    // 0: Nr.crt (<29) | 1: Document (29..160) | 2: Scadență (160..210) | 3: Data plății (210..263)
    // 4: Ctg (263..285) | 5: Oblig. atribut (285..318) | 6: Oblig. sumă (318..375) | 7: Neachitată (375..433)
    // 8: Dobândă (433..495) | 9: Penalități (495..559) | 10: Încas. atribut (559..610) | 11: Încas. sumă (610..662)
    // 12: Creditat/ramb. (662..742) | 13: Diferență (742..800) | 14: Modul (>=800)
    private static string ColumnKey(double x) => x switch
    {
        < 29 => "crt",
        < 160 => "doc",
        < 210 => "scad",
        < 263 => "datapl",
        < 285 => "ctg",
        < 318 => "ob_atr",
        < 375 => "oblig",
        < 433 => "neach",
        < 495 => "dob",
        < 559 => "pen",
        < 610 => "inc_atr",
        < 662 => "inc",
        < 742 => "cred",
        < 800 => "dif",
        _ => "modul"
    };

    private static Movement ParseMovement(string accountCode, List<PdfCell> cols)
    {
        var mv = new Movement { AccountCode = accountCode };
        foreach (var c in cols)
        {
            var val = c.Text.Trim();
            switch (ColumnKey(c.X))
            {
                case "crt": mv.NrCrt = val; break;
                case "doc": mv.Document = val; break;
                case "scad": mv.Scadenta = val; break;
                case "datapl": mv.DataPlatii = val; break;
                case "ctg": mv.CtgSume = val; break;
                case "oblig": mv.ObligatiePlata = ParseAmount(val); break;
                case "neach": mv.Neachitata = ParseAmount(val); break;
                case "dob": mv.Dobanda = ParseAmount(val); break;
                case "pen": mv.Penalitati = ParseAmount(val); break;
                case "inc_atr": mv.IncasariAtribut = val; break;
                case "inc": mv.Incasari = ParseAmount(val); break;
                case "cred": mv.Creditat = ParseAmount(val); break;
                case "dif": mv.Diferenta = ParseAmount(val); break;
                case "modul": mv.Modul = val; break;
            }
        }
        return mv;
    }

    private static void ApplyTotals(Account acc, IEnumerable<PdfCell> cells)
    {
        foreach (var c in cells)
        {
            var v = ParseAmount(c.Text);
            switch (ColumnKey(c.X))
            {
                case "oblig": acc.ObligatieTotala = v; break;
                case "neach": acc.Neachitata = v; break;
                case "dob": acc.Dobanda = v; break;
                case "pen": acc.Penalitati = v; break;
                case "inc": acc.Incasari = v; break;
                case "cred": acc.Creditat = v; break;
                case "dif": acc.Diferenta = v; break;
            }
        }
    }

    private static void ApplyGrandTotals(Analysis analysis, IEnumerable<PdfCell> cells)
    {
        foreach (var c in cells)
        {
            var v = ParseAmount(c.Text);
            switch (ColumnKey(c.X))
            {
                case "oblig": analysis.OfficialObligatii = v; break;
                case "neach": analysis.OfficialNeachitate = v; break;
                case "dob": analysis.OfficialDobanda = v; break;
                case "pen": analysis.OfficialPenalitati = v; break;
                case "inc": analysis.OfficialIncasari = v; break;
                case "cred": analysis.OfficialCreditat = v; break;
                case "dif": analysis.OfficialDiferenta = v; break;
            }
        }
    }

    private static decimal ParseAmount(string raw)
    {
        var s = raw.Trim().Replace(" ", "");
        if (string.IsNullOrEmpty(s)) return 0m;
        if (decimal.TryParse(s, NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v))
            return v;
        if (decimal.TryParse(s.Replace(".", "").Replace(',', '.'), NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v))
            return v;
        return 0m;
    }

    private static string DescribeDocument(string doc)
    {
        if (string.IsNullOrWhiteSpace(doc)) return "";
        if (doc.StartsWith("DEC.IMP", StringComparison.OrdinalIgnoreCase)) return "Decizie impunere";
        if (doc.StartsWith("DEC.ACC", StringComparison.OrdinalIgnoreCase)) return "Decizie accesorii";
        if (doc.StartsWith("DEC.", StringComparison.OrdinalIgnoreCase) || doc.StartsWith("DEC/", StringComparison.OrdinalIgnoreCase)) return "Declarație";
        if (doc.StartsWith("REC", StringComparison.OrdinalIgnoreCase)) return "Rectificativă";
        if (doc.StartsWith("I/", StringComparison.OrdinalIgnoreCase)) return "Încasare / plată";
        if (doc.StartsWith("C_D/", StringComparison.OrdinalIgnoreCase)) return "Compensare (de unde)";
        if (doc.StartsWith("C_C/", StringComparison.OrdinalIgnoreCase) || doc.StartsWith("C-C/", StringComparison.OrdinalIgnoreCase)) return "Compensare (către)";
        if (doc.StartsWith("S_C_C/", StringComparison.OrdinalIgnoreCase)) return "Storno compensare";
        if (doc.StartsWith("PCV", StringComparison.OrdinalIgnoreCase)) return "Proces-verbal";
        return doc;
    }

    private static IEnumerable<Func<byte[]>> InflateAttempts(byte[] raw)
    {
        yield return () => InflateDeflate(raw, 0, raw.Length);
        if (raw.Length > 2) yield return () => InflateDeflate(raw, 2, raw.Length - 2);
        if (raw.Length > 6) yield return () => InflateDeflate(raw, 2, raw.Length - 6);
    }

    private static byte[] InflateDeflate(byte[] raw, int offset, int count)
    {
        using var msIn = new MemoryStream(raw, offset, count, writable: false);
        using var ds = new DeflateStream(msIn, CompressionMode.Decompress);
        using var msOut = new MemoryStream();
        ds.CopyTo(msOut);
        return msOut.ToArray();
    }

    private static string UnescapePdfString(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\\' && i + 1 < s.Length)
            {
                char n = s[++i];
                switch (n)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case '(': sb.Append('('); break;
                    case ')': sb.Append(')'); break;
                    case '\\': sb.Append('\\'); break;
                    case >= '0' and <= '7':
                    {
                        var oct = new string(n, 1);
                        while (i + 1 < s.Length && s[i + 1] is >= '0' and <= '7' && oct.Length < 3)
                            oct += s[++i];
                        sb.Append((char)Convert.ToInt32(oct, 8));
                        break;
                    }
                    default: sb.Append(n); break;
                }
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}
