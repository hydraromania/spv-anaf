using SpvAnaf.App.Services;
using Xunit;

namespace SpvAnaf.Tests;

public class AnafDeclsClientTests
{
    [Fact]
    public void ParseRecipisaId_ExtractsIdFromSuccessMarker()
    {
        var resp = "<html><body>Document transmis<b style=\"color: #000000\">1234567890</b> cu succes</body></html>";
        Assert.Equal("1234567890", AnafDeclsClient.ParseRecipisaId(resp));
    }

    [Fact]
    public void ParseRecipisaId_ReturnsNull_WhenNoMarker()
    {
        Assert.Null(AnafDeclsClient.ParseRecipisaId("<html>eroare oarecare</html>"));
    }

    [Fact]
    public void ParseRecipisaId_ReturnsNull_ForEmptyOrNull()
    {
        Assert.Null(AnafDeclsClient.ParseRecipisaId(""));
        Assert.Null(AnafDeclsClient.ParseRecipisaId("   "));
        Assert.Null(AnafDeclsClient.ParseRecipisaId(null!));
    }

    [Fact]
    public void ParseRecipisaId_TrimsWhitespace()
    {
        Assert.Equal("42", AnafDeclsClient.ParseRecipisaId("<b style=\"color: #000000\">  42  </b>"));
    }
}