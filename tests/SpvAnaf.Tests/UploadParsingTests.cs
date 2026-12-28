using SpvAnaf.App.Services;
using Xunit;

namespace SpvAnaf.Tests;

/// <summary>Parserul de răspuns la upload ANAF (index_incarcare) — JSON și XML, tolerant.</summary>
public sealed class UploadParsingTests
{
    [Fact]
    public void Parse_JsonNumericIndex()
    {
        var (id, raw) = AnafUploadParsing.Parse("""{"index_incarcare":123456}""");
        Assert.Equal("123456", id);
        Assert.Contains("index_incarcare", raw);
    }

    [Fact]
    public void Parse_JsonStringIdIncarcare()
    {
        var (id, _) = AnafUploadParsing.Parse("""{"id_incarcare":"abc-99"}""");
        Assert.Equal("abc-99", id);
    }

    [Fact]
    public void Parse_XmlAttribute()
    {
        var (id, _) = AnafUploadParsing.Parse("""<raspuns index_incarcare="77"/>""");
        Assert.Equal("77", id);
    }

    [Fact]
    public void Parse_PlainTextKeepsRawNoId()
    {
        var (id, raw) = AnafUploadParsing.Parse("Eroare: fisier invalid");
        Assert.Equal(string.Empty, id);
        Assert.Equal("Eroare: fisier invalid", raw);
    }

    [Fact]
    public void Parse_EmptyBody()
    {
        var (id, raw) = AnafUploadParsing.Parse("");
        Assert.Equal(string.Empty, id);
        Assert.Equal(string.Empty, raw);
    }

    [Fact]
    public void Parse_JsonArrayNoId()
    {
        var (id, _) = AnafUploadParsing.Parse("""[{"a":1}]""");
        Assert.Equal(string.Empty, id);
    }
}