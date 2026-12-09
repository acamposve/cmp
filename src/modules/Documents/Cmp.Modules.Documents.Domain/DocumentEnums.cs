using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Documents.Domain;

/// <summary>Identificador fuerte del documento (UUID v7, constitution §24.1).</summary>
public sealed record DocumentId(Guid Value)
{
    public static DocumentId New() => new(Guid.CreateVersion7());
    public static DocumentId From(Guid value) => new(value);
}

/// <summary>Tipos documentales (Doc 12 §2.1, constitution §13.6).</summary>
public enum DocumentType
{
    /// <summary>Factura original (comprobante PDF, Doc 08): inmutable, conservación permanente.</summary>
    InvoiceOriginal,

    /// <summary>Evidencia de incidente de seguridad (constitution §19.3).</summary>
    IncidentEvidence,

    /// <summary>Evidencia de consentimiento (constitution §16.2).</summary>
    ConsentEvidence,

    /// <summary>Documento comercial general.</summary>
    GeneralCommercial
}

/// <summary>Estado del ciclo de vida (Doc 12 §2.1 regla 4).</summary>
public enum DocumentStatus
{
    /// <summary>Disponible para consulta y descarga.</summary>
    Active,

    /// <summary>Archivo lógico permanente: conservado y consultable, fuera de listados operativos.</summary>
    LogicallyArchived,

    /// <summary>Lápida: el objeto binario fue borrado del Object Storage; metadatos retenidos.</summary>
    PhysicallyDeleted
}
