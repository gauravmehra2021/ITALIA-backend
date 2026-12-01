using System.Text.RegularExpressions;
using SSeuropa.Domain.Exceptions;

namespace SSeuropa.Application.Common;

/// <summary>
/// Student mobile numbers, stored as "+{country code} {number}" (for example "+39 3533763911") so a
/// WhatsApp link (wa.me/{digits}) opens the right chat. Older numbers saved without a country code are
/// kept exactly as they are; they are only changed when someone edits them.
/// </summary>
public static partial class PhoneNumbers
{
    public const int MaxLength = 25;

    [GeneratedRegex(@"^\+(\d{1,4})\s+(.+)$")]
    private static partial Regex CodeAndRest();

    [GeneratedRegex(@"^[+\d][\d\s\-()./]{5,}$")]
    private static partial Regex LooseNumber();

    [GeneratedRegex(@"^\[([^\]]*)\]\s*(.*)$")]
    private static partial Regex EnquiryFormat();

    /// <summary>True when the number starts with "+" and a country code.</summary>
    public static bool HasCountryCode(string? value) => !string.IsNullOrWhiteSpace(value) && value.TrimStart().StartsWith('+');

    /// <summary>
    /// Cleans a number typed in a form. "+39 353 376-3911" becomes "+39 3533763911", "0039…" is read as "+39…".
    /// Without a country code: refused when <paramref name="requireCountryCode"/>, otherwise kept as typed.
    /// Returns null for an empty value.
    /// </summary>
    public static string? Clean(string? value, bool requireCountryCode)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (text.StartsWith("00", StringComparison.Ordinal)) text = "+" + text[2..];

        if (text.StartsWith('+'))
        {
            var match = CodeAndRest().Match(text);
            string result;
            int digitCount;
            if (match.Success)
            {
                var rest = Digits(match.Groups[2].Value);
                result = $"+{match.Groups[1].Value} {rest}";
                digitCount = match.Groups[1].Value.Length + rest.Length;
                if (rest.Length < 5 || match.Groups[2].Value.Any(c => !char.IsDigit(c) && " -().".IndexOf(c) < 0))
                    throw Invalid();
            }
            else
            {
                var all = Digits(text);
                if (text.Skip(1).Any(c => !char.IsDigit(c) && " -().".IndexOf(c) < 0)) throw Invalid();
                result = "+" + all;
                digitCount = all.Length;
            }
            if (digitCount is < 7 or > 15) throw Invalid();
            return result;
        }

        if (requireCountryCode)
            throw new ValidationDomainException("Choose the country code and enter the mobile number.");
        if (text.Length > MaxLength || !LooseNumber().IsMatch(text)) throw Invalid();
        return text;
    }

    /// <summary>
    /// The website form saves "[Country] number". Turn it into "+code number" when the number itself has no
    /// code and the country is known; otherwise keep the number as it was typed.
    /// </summary>
    public static string? FromEnquiry(string? phone)
    {
        var text = phone?.Trim();
        if (string.IsNullOrEmpty(text) || text == "-") return null;

        var country = string.Empty;
        var match = EnquiryFormat().Match(text);
        if (match.Success)
        {
            country = match.Groups[1].Value.Trim();
            text = match.Groups[2].Value.Trim();
        }
        if (string.IsNullOrEmpty(text)) return null;

        try
        {
            if (text.StartsWith('+') || text.StartsWith("00", StringComparison.Ordinal)) return Clean(text, requireCountryCode: false);
            if (DialCodeOf(country) is { } code)
            {
                var digits = Digits(text);
                // Italian numbers keep their leading 0 (landlines); elsewhere the trunk 0 is dropped.
                if (code != "39" && digits.StartsWith('0')) digits = digits[1..];
                if (digits.Length >= 5) return $"+{code} {digits}";
            }
        }
        catch (ValidationDomainException)
        {
            // Unusual text from the website: keep it as typed below.
        }
        return text.Length > MaxLength ? text[..MaxLength] : text;
    }

    private static string Digits(string value) => new(value.Where(char.IsDigit).ToArray());

    private static ValidationDomainException Invalid() =>
        new("Please enter a valid mobile number with its country code, for example +39 333 1234567.");

    private static string? DialCodeOf(string country) => country.Trim().ToLowerInvariant() switch
    {
        "italy" or "italia" => "39",
        "india" => "91",
        "pakistan" => "92",
        "bangladesh" => "880",
        "nepal" => "977",
        "sri lanka" => "94",
        "united kingdom" or "uk" or "england" => "44",
        "germany" => "49",
        "france" => "33",
        "spain" => "34",
        "portugal" => "351",
        "greece" => "30",
        "switzerland" => "41",
        "austria" => "43",
        "united arab emirates" or "uae" => "971",
        "saudi arabia" => "966",
        "qatar" => "974",
        "kuwait" => "965",
        "united states" or "usa" or "canada" => "1",
        _ => null
    };
}
