namespace Cmp.Modules.Documents.Domain;

/// <summary>Violación de validación del documento (constitution §13.2).</summary>
public class DocumentValidationException(string message) : InvalidOperationException(message);

/// <summary>El archivo excede el límite estricto de 10 MB (constitution §13.2).</summary>
public sealed class DocumentTooLargeException(long actualBytes)
    : InvalidOperationException(FormattableString.Invariant(
        $"El archivo excede el límite estricto de 10 MB ({actualBytes.ToString(System.Globalization.CultureInfo.InvariantCulture)} bytes)."));

/// <summary>El documento es de un tipo protegido (InvoiceOriginal): eliminación prohibida (constitution §13.6).</summary>
public sealed class ProtectedDocumentTypeException(string message) : InvalidOperationException(message);

/// <summary>La operación exige step-up MFA verificado (Doc 12 §4.3).</summary>
public sealed class StepUpVerificationRequiredException(string message) : InvalidOperationException(message);

/// <summary>El PDF contiene contenido activo prohibido (/JS, /OpenAction, ...) (constitution §13.2).</summary>
public sealed class ActiveContentForbiddenException(string message) : DocumentValidationException(message);
