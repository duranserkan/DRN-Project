namespace DRN.Framework.Hosting.Utils;

internal static class HttpToken
{
    internal static bool IsValid(string value)
    {
        if (value.Length == 0) return false;
        foreach (var c in value.AsSpan())
            if (!char.IsAsciiLetterOrDigit(c) && !"!#$%&'*+-.^_`|~".Contains(c))
                return false;

        return true;
    }
}
