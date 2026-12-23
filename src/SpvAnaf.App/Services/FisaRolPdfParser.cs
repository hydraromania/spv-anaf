using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SpvAnaf.App.Services;

/// <summary>
/// Citire simplificată (best-effort) a Fișei Rol / Fișei Fiscale livrate de ANAF SPV în format PDF.
/// Nu adaugă dependințe noi: dezipează fluxurile /FlateDecode cu DeflateStream și extrage
/// șirurile de text din obiectele BT...ET ale conținutului.
/// </summary>
public static class FisaRolPdfParser
{
    private static readonly Encoding Latin1 = Encoding.GetEncoding("ISO-8859-1");

    private static readonly Regex StreamRegex = new(
        @"stream\r?\n(.*?)\r?\nendstream", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex TextObjectRegex = new(@"\bBT\b(.*?)\bET\b", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex StringRegex = new(@"\((?:[^()\\]|\\.)*\)", RegexOptions.Compiled);

    // Linie ce deschide un bloc de obligatie: cod (3-4 cifre) + denumire
    private static readonly Regex ObligationLineRegex = new(
        @"(\d{3,4})\s{2,}([A-ZĂÂÎȘȚ][^\n]{10,})", RegexOptions.Multiline | RegexOptions.Compiled);

    private static readonly Regex CategoryRegex = new(
        @"\b(Comp_PL|Comp_D|SCES|SCCS|Pl|D)\b", RegexOptions.Compiled);
    private static readonly Regex NumberRegex = new(@"-?\d+", RegexOptions.Compiled);
    private static readonly Regex DateRegex = new(@"\d{2}/\d{2}/\d{4}", RegexOptions.Compiled);

    public sealed class Account
    {
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public decimal Plati { get; set; }      // sume efectuate (categorie Pl)
        public decimal Datorii { get; set; }    // sume neachitate (categorie D)
        public decimal Sold => Plati - Datorii;
        public string Tip =>
            Sold > 0 ? "Creditor (plată în plus)" :
            Sold < 0 ? "Debitor (datorie)" : "Echilibrat";
    }

    public sealed class Analysis
    {
        public string SourceFile { get; set; } = "";
        public string SourceDate { get; set; } = "";
        public List<Account> Accounts { get; } = new();
        public decimal TotalPlati => Accounts.Sum(a => a.Plati);
        public decimal TotalDatoriiBrute => Accounts.Sum(a => a.Datorii);
        public decimal TotalDatorii => Accounts.Where(a => a.Sold < 0).Sum(a => -a.Sold);
        public decimal TotalDisponibil => Accounts.Where(a => a.Sold > 0).Sum(a => a.Sold);
        public int ConturiCreditor => Accounts.Count(a => a.Sold > 0);
        public int ConturiDebitor => Accounts.Count(a => a.Sold < 0);
    }

    public static string ExtractText(string pdfPath)
    {
        var data = File.ReadAllBytes(pdfPath);
        var latin = Latin1.GetString(data);
        var sb = new StringBuilder();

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
            if (dec == null || !dec.Contains((byte)'B') || !dec.Contains((byte)'T')) continue;

            foreach (Match obj in TextObjectRegex.Matches(Latin1.GetString(dec)))
            {
                var texts = new List<string>();
                foreach (Match st in StringRegex.Matches(obj.Groups[1].Value))
                {
                    var s = st.Value;
                    s = s.Substring(1, s.Length - 2);
                    s = UnescapePdfString(s);
                    texts.Add(s);
                }
                if (texts.Count > 0)
                    sb.Append(string.Join(" ", texts)).Append('\n');
            }
        }
        return sb.ToString();
    }

    private static IEnumerable<Func<byte[]>> InflateAttempts(byte[] raw)
    {
        // raw deflate
        yield return () => InflateDeflate(raw, 0, raw.Length);
        // zlib wrapper: skip 2-byte CMF/FLG
        if (raw.Length > 2) yield return () => InflateDeflate(raw, 2, raw.Length - 2);
        // zlib wrapper without adler trailer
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
        var sb = new StringBuilder();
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
                    case var nn when nn >= '0' && nn <= '7':
                    {
                        var oct = new string(nn, 1);
                        while (i + 1 < s.Length && s[i + 1] >= '0' && s[i + 1] <= '7' && oct.Length < 3)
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

    public static Analysis Analyze(string rawText, string sourceFile = "", string sourceDate = "")
    {
        var result = new Analysis { SourceFile = sourceFile, SourceDate = sourceDate };

        // Eliminăm footerele de pagină (conțin CUI-ul și alte cifre mari care distorsionează sumele)
        var text = Regex.Replace(rawText, @"Pag\.\s*\d+\s*/\s*\d+.*?Editat la data de:\s*", " ", RegexOptions.Singleline);
        text = Regex.Replace(text, @"cui\s*:\s*\d+", " ", RegexOptions.IgnoreCase);

        var matches = ObligationLineRegex.Matches(text).Cast<Match>().ToList();
        Dictionary<string, Account> merged = new();

        for (int i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            var code = m.Groups[1].Value;
            var name = m.Groups[2].Value.Trim();

            var start = m.Index + m.Length;
            var end = i + 1 < matches.Count ? matches[i + 1].Index : text.Length;
            var block = text[start..end];

            var pl = ParseCategory(block, "Pl");
            var di = ParseCategory(block, "D");

            if (!merged.TryGetValue(code, out var acc))
            {
                acc = new Account { Code = code, Name = name };
                merged[code] = acc;
            }
            acc.Plati += pl;
            acc.Datorii += di;
        }

        foreach (var acc in merged.Values.OrderBy(a => a.Code))
            result.Accounts.Add(acc);
        return result;
    }

    private static decimal ParseCategory(string block, string category)
    {
        var total = 0m;
        var allTokens = CategoryRegex.Matches(block).Cast<Match>().ToList();
        for (int i = 0; i < allTokens.Count; i++)
        {
            var cm = allTokens[i];
            if (cm.Groups[1].Value != category) continue;
            var s = cm.Index + cm.Length;
            var we = i + 1 < allTokens.Count ? allTokens[i + 1].Index : block.Length;

            var window = block[s..we];
            window = Regex.Replace(window, @"[A-Za-z]+\s*/\s*[\w]+", " ");   // C_D/22695, DEC./942553190, I/NC5316
            window = Regex.Replace(window, @"\d+\s*/\s*[A-Za-z]+", " ");   // 24/SCES
            window = DateRegex.Replace(window, " ");
            var nums = NumberRegex.Matches(window)
                .Select(nm => decimal.TryParse(nm.Value, out var v) ? (decimal?)v : null)
                .Where(v => v.HasValue && v.Value != 0 && Math.Abs(v.Value) <= 999_999)
                .Select(v => v!.Value);
            if (nums.Any())
                total += nums.Max();
        }
        return total;
    }
}
