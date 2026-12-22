using System.Text.RegularExpressions;

namespace SmartUndercutBot.Core.Services;

/// <summary>
/// Reads an amount the way people type one: 25000, 25,000, 30k, 1.5m. Anything it cannot
/// be sure about is refused, because the result may be a spending limit.
/// </summary>
public static partial class AmountText
{
    public static bool TryRead(string? text, out long amount)
    {
        amount = 0;
        var typed = (text ?? string.Empty).Trim().Replace('\u00A0', ' ').Replace('\u202F', ' ');
        if (Whole().IsMatch(typed) || Grouped().IsMatch(typed))
            return long.TryParse(string.Concat(typed.Where(char.IsAsciiDigit)), out amount);
        if (Short().Match(typed) is not { Success: true } match)
            return false;
        if (!decimal.TryParse(match.Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out var number) || number > 1_000_000)
            return false;
        amount = (long)(number * (match.Groups[2].Value is "k" or "K" ? 1_000 : 1_000_000));
        return true;
    }

    [GeneratedRegex(@"^[0-9]{1,18}$")]
    private static partial Regex Whole();

    // One and the same separator between groups of exactly three.
    [GeneratedRegex(@"^[0-9]{1,3}(?:([,. '’])[0-9]{3})(?:\1[0-9]{3})*$")]
    private static partial Regex Grouped();

    // At most two decimals: 1,125m could mean either of two very different amounts.
    [GeneratedRegex(@"^([0-9]{1,7}(?:[.,][0-9]{1,2})?) ?([kKmM])$")]
    private static partial Regex Short();
}
