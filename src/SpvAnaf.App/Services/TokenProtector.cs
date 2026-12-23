using System.Security.Cryptography;
using System.Text;

namespace SpvAnaf.App.Services;

public static class TokenProtector
{
    public const string Prefix = "dpapi:";

    public static string Protect(string? plain)
    {
        if (string.IsNullOrEmpty(plain))
            return string.Empty;

        var encrypted = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(plain),
            optionalEntropy: null,
            scope: DataProtectionScope.CurrentUser);

        return Prefix + Convert.ToBase64String(encrypted);
    }

    public static string Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        if (!value.StartsWith(Prefix, StringComparison.Ordinal))
            return value;

        var encrypted = Convert.FromBase64String(value[Prefix.Length..]);
        var decrypted = ProtectedData.Unprotect(
            encrypted,
            optionalEntropy: null,
            scope: DataProtectionScope.CurrentUser);

        return Encoding.UTF8.GetString(decrypted);
    }
}
