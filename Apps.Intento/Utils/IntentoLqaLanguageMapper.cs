using Blackbird.Applications.Sdk.Common.Exceptions;

namespace Apps.Intento.Utils;

public static class IntentoLqaLanguageMapper
{
    private static readonly char[] Separators = ['-', '_'];

    public static string ToIntentoCode(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
            throw new PluginMisconfigurationException("Language is required.");

        var trimmed = language.Trim();
        var separator = trimmed.IndexOfAny(Separators);
        var code = separator > 0 ? trimmed[..separator] : trimmed;

        return code.ToLowerInvariant();
    }
}
