namespace Cmp.BuildingBlocks.Domain;

/// <summary>Tipo de error de negocio, alineado con la gobernanza RFC 9457 de la API (Doc 09 §6).</summary>
public enum ErrorType
{
    /// <summary>Error de validación de entrada (HTTP 400).</summary>
    Validation,

    /// <summary>Recurso no encontrado; anti-enumeración usa 404 genérico (Doc 03 §4).</summary>
    NotFound,

    /// <summary>Conflicto de estado o invariante violada (HTTP 409).</summary>
    Conflict,

    /// <summary>Credenciales o sesión inválidas (HTTP 401).</summary>
    Unauthorized,

    /// <summary>Permiso insuficiente (HTTP 403).</summary>
    Forbidden,

    /// <summary>Violación de integridad de datos o de cadena de auditoría (HTTP 409/500).</summary>
    IntegrityViolation
}

/// <summary>
/// Error estructurado inmutable. Sustituye a las excepciones como control de flujo
/// de negocio; el código es estable y apto para mapear a RFC 9457 (Doc 09 §6).
/// </summary>
public sealed record Error
{
    /// <summary>Código estable del error, p. ej. "Companies.TaxId.Invalid".</summary>
    public string Code { get; }

    /// <summary>Mensaje descriptivo para el desarrollador/operador. Nunca contiene PII (constitution §14).</summary>
    public string Message { get; }

    /// <summary>Categoría del error para el mapeo HTTP.</summary>
    public ErrorType Type { get; }

    private Error(string code, string message, ErrorType type)
    {
        Code = code;
        Message = message;
        Type = type;
    }

    public static Error Validation(string code, string message) => new(code, message, ErrorType.Validation);
    public static Error NotFound(string code, string message) => new(code, message, ErrorType.NotFound);
    public static Error Conflict(string code, string message) => new(code, message, ErrorType.Conflict);
    public static Error Unauthorized(string code, string message) => new(code, message, ErrorType.Unauthorized);
    public static Error Forbidden(string code, string message) => new(code, message, ErrorType.Forbidden);
    public static Error IntegrityViolation(string code, string message) => new(code, message, ErrorType.IntegrityViolation);

    public override string ToString() => $"[{Type}] {Code}: {Message}";

    public static readonly Error None = new(string.Empty, string.Empty, ErrorType.Validation);
}
