using System.Globalization;
using System.Text.RegularExpressions;

namespace Emcgo.Generation;

public static partial class PromptService
{
    public static string Expand(string template, string itemName, int targetSize, string sourceSize)
    {
        if (string.IsNullOrWhiteSpace(template))
            throw new ArgumentException("A prompt template is required.", nameof(template));
        if (string.IsNullOrWhiteSpace(itemName))
            throw new ArgumentException("Enter an item name.", nameof(itemName));
        if (itemName.Trim().Length > 500)
            throw new ArgumentException("The item name must contain at most 500 characters.", nameof(itemName));
        if (targetSize is not (16 or 32))
            throw new ArgumentOutOfRangeException(nameof(targetSize), "The target grid must be 16 or 32 pixels.");
        string cellSize;
        if (sourceSize == "auto")
            cellSize = $"1/{targetSize.ToString(CultureInfo.InvariantCulture)} of the square sprite area's side length";
        else if (TryParseSize(sourceSize, out var width, out var height))
            cellSize = (Math.Min(width, height) / (double)targetSize).ToString("0.########", CultureInfo.InvariantCulture);
        else
            throw new ArgumentException("Use auto or an explicit source size such as 1024x1024.", nameof(sourceSize));

        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["item_name"] = itemName.Trim(),
            ["grid_size"] = targetSize.ToString(CultureInfo.InvariantCulture),
            ["cell_size"] = cellSize,
            ["palette_size"] = (targetSize == 16 ? 16 : 24).ToString(CultureInfo.InvariantCulture),
            ["style_rules"] = targetSize == 16
                ? "For this 16-pixel sprite, prioritize the silhouette and large connected color clusters. Simplify secondary details and use only 2-3 discrete shades per material. Keep identifying features such as stems, handles, and necks connected and at least one whole logical pixel wide."
                : "For this 32-pixel sprite, keep a clear silhouette and connected color clusters. Use only 3-4 discrete shades per material, with a few deliberate details and compact highlights. Keep identifying features such as stems, handles, and necks connected and at least one whole logical pixel wide."
        };

        var result = Placeholder().Replace(template, match =>
        {
            var name = match.Groups[1].Value;
            if (!values.TryGetValue(name, out var replacement))
                throw new ArgumentException($"Unknown prompt placeholder: {{{name}}}.", nameof(template));
            return replacement;
        });

        // Check only the template so braces in a user's item name are never reinterpreted.
        if (Placeholder().Replace(template, "").IndexOfAny(['{', '}']) >= 0)
            throw new ArgumentException("The prompt contains an incomplete placeholder.", nameof(template));
        if (result.Length > 32_000)
            throw new ArgumentException("The expanded prompt exceeds 32000 characters.", nameof(template));
        return result;
    }

    public static bool IsPreviousDefaultTemplate(string? template)
    {
        if (template is null)
            return false;
        var normalized = template.Replace("\r\n", "\n", StringComparison.Ordinal);
        return string.Equals(normalized,
                   ApiSettings.PreviousCurrentDefaultPromptTemplate.Replace("\r\n", "\n", StringComparison.Ordinal),
                   StringComparison.Ordinal)
            || string.Equals(normalized,
                   ApiSettings.PreviousDefaultPromptTemplate.Replace("\r\n", "\n", StringComparison.Ordinal),
                   StringComparison.Ordinal);
    }

    public static bool TryParseSize(string? value, out int width, out int height)
    {
        width = height = 0;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        var parts = value.Split('x');
        return parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out width)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out height)
            && width > 0 && height > 0;
    }

    [GeneratedRegex(@"\{([^{}]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();
}
