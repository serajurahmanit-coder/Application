using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text;

namespace Application.Identity.Contracts;

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
public sealed class PersonalNameAttribute(bool required = true) : ValidationAttribute
{
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Trim().Normalize(NormalizationForm.FormC);
    }

    public override bool IsValid(object? value)
    {
        if (value is not null and not string) return false;
        string? name;
        try { name = Normalize((string?)value); }
        catch (ArgumentException) { return false; }
        if (name is null) return !required;
        if (name.Length > 100) return false;
        var runes = name.EnumerateRunes().ToArray();
        static bool Letter(Rune r) => Rune.IsLetter(r);
        static bool LetterOrMark(Rune r) => Letter(r) || Rune.GetUnicodeCategory(r) is
            UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
        return LetterOrMark(runes[0]) && LetterOrMark(runes[^1]) && runes.Any(Letter)
            && runes.All(r => LetterOrMark(r) || r.Value is ' ' or 0x27 or 0x2019 or '-');
    }

    public override string FormatErrorMessage(string name) =>
        $"{name} must contain 1-100 characters: letters and marks, with internal spaces, apostrophes or hyphens.";
}
