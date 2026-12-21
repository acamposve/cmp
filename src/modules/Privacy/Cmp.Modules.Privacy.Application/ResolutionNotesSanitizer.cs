using System.Text.RegularExpressions;
using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Privacy.Application;

/// <summary>
/// Sanitizador de notas de resolución (Doc 13 §2.3 regla 3, constitution §14 y Doc 11
/// §3.1): las notas describen la resolución administrativa, NUNCA datos personales.
/// Fail-closed: si se detecta PII, la nota se rechaza (no se persiste).
/// </summary>
public static partial class ResolutionNotesSanitizer
{
    /// <summary>Máxima longitud administrativa de las notas (constitution §14: minimización).</summary>
    public const int MaxNoteLength = 1000;

    [GeneratedRegex(
        @"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}" +    // email
        @"|\+\d[\d\s().-]{7,}\d" +                              // teléfono (+34 612 345 678)
        @"|\b\d{3}-?\d{2}-?\d{4}\b" +                           // SSN-like
        @"|\b(?:\d[ -]*?){13,19}\b",                            // tarjeta (13-19 dígitos)
        RegexOptions.CultureInvariant)]
    private static partial Regex PiiPattern();

    public static bool ContainsPii(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return PiiPattern().IsMatch(text);
    }

    /// <summary>
    /// Valida y normaliza una nota administrativa: sin PII (fail-closed), longitud
    /// acotada y texto recortado.
    /// </summary>
    public static Result<string> Sanitize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Result.Failure<string>(
                Error.Validation("Privacy.Notes.Required", "Las notas de resolución son obligatorias."));
        }

        var trimmed = text.Trim();
        if (trimmed.Length > MaxNoteLength)
        {
            return Result.Failure<string>(Error.Validation(
                "Privacy.Notes.TooLong",
                $"Las notas de resolución no pueden exceder {MaxNoteLength} caracteres."));
        }

        if (ContainsPii(trimmed))
        {
            return Result.Failure<string>(Error.Validation(
                "Privacy.Notes.PiiDetected",
                "Las notas de resolución no pueden contener datos personales (constitution §14, Doc 11 §3.1)."));
        }

        return Result<string>.Success(trimmed);
    }
}
