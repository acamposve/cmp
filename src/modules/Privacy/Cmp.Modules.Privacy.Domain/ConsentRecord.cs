using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Privacy.Domain;

/// <summary>Identificador fuerte de consentimiento (UUID v7, Doc 13 §2.1).</summary>
public sealed record ConsentId
{
    public Guid Value { get; }

    private ConsentId(Guid value)
    {
        Value = value;
    }

    public static ConsentId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("El identificador de consentimiento no puede ser vacío.", nameof(value));
        }

        return new ConsentId(value);
    }

    public override string ToString() => Value.ToString();
}

/// <summary>Base jurídica del tratamiento (Doc 13 §2.1, constitution §16.2).</summary>
public enum LegalBasis
{
    /// <summary>Consentimiento (art. 6.1.a GDPR / base ARCO).</summary>
    Consent,

    /// <summary>Ejecución de contrato.</summary>
    Contract,

    /// <summary>Obligación legal.</summary>
    LegalObligation,

    /// <summary>Interés legítimo (con evaluación registrada).</summary>
    LegitimateInterest,
}

/// <summary>Estado vigente del consentimiento (Doc 13 §2.1).</summary>
public enum ConsentStatus
{
    Active,
    Revoked,
}

/// <summary>
/// Agregado ConsentRecord (Doc 13 §2.1, constitution §16.2): registro completo de
/// consentimiento con inmutabilidad histórica. El registro de otorgamiento es
/// inmutable: la revocación crea una transición nueva, nunca sobrescribe el histórico.
/// </summary>
public sealed class ConsentRecord : AggregateRoot<ConsentId>
{
    /// <summary>Titular del consentimiento (UserId UUID v7, sin PII, constitution §14).</summary>
    public Guid UserId { get; private set; }

    /// <summary>Empresa vinculada; null para consentimientos de plataforma (Doc 13 §2.2).</summary>
    public Guid? CompanyId { get; private set; }

    /// <summary>Código de finalidad (p. ej. "terms.v1", "marketing.email").</summary>
    public string Purpose { get; private set; } = string.Empty;

    /// <summary>Base jurídica registrada también cuando el tratamiento no depende del consentimiento.</summary>
    public LegalBasis LegalBasis { get; private set; }

    /// <summary>Versión EXACTA del aviso/política aceptada (constitution §16.2).</summary>
    public string TextVersion { get; private set; } = string.Empty;

    /// <summary>Fecha/hora de otorgamiento (UTC estricto, constitution §23.5).</summary>
    public DateTimeOffset GrantedAtUtc { get; private set; }

    /// <summary>Origen técnico del otorgamiento (IP / User-Agent, constitution §16.2).</summary>
    public ConsentOrigin Origin { get; private set; } = new(null, null);

    /// <summary>Estado VIGENTE: proyección del historial (Active | Revoked).</summary>
    public ConsentStatus Status { get; private set; }

    /// <summary>Fecha de revocación (constitution §16.2); null mientras esté activo.</summary>
    public DateTimeOffset? RevokedAt { get; private set; }

    /// <summary>Evidencia documental en cmp_documents (Doc 12, ConsentEvidence).</summary>
    public Guid? EvidenceDocumentId { get; private set; }

    /// <summary>Historial append-only de transiciones (constitution §16.2).</summary>
    public IReadOnlyList<ConsentTransition> History => _history;

    private readonly List<ConsentTransition> _history = [];

    private ConsentRecord(ConsentId id) : base(id)
    {
    }

    /// <summary>
    /// Rehidratación desde persistencia (Doc 01 §5.2): reconstruye el agregado con
    /// su historial append-only completo. Solo el repositorio de Infrastructure
    /// puede invocarlo; el estado reconstruido es idéntico al persistido.
    /// </summary>
    internal static ConsentRecord Rehydrate(
        ConsentId id,
        Guid userId,
        Guid? companyId,
        string purpose,
        LegalBasis legalBasis,
        string textVersion,
        DateTimeOffset grantedAtUtc,
        ConsentOrigin origin,
        ConsentStatus status,
        DateTimeOffset? revokedAt,
        Guid? evidenceDocumentId,
        IReadOnlyList<ConsentTransition> history)
    {
        var consent = new ConsentRecord(id)
        {
            UserId = userId,
            CompanyId = companyId,
            Purpose = purpose,
            LegalBasis = legalBasis,
            TextVersion = textVersion,
            GrantedAtUtc = grantedAtUtc,
            Origin = origin,
            Status = status,
            RevokedAt = revokedAt,
            EvidenceDocumentId = evidenceDocumentId,
        };
        ((List<ConsentTransition>)consent._history).AddRange(history);
        return consent;
    }

    /// <summary>
    /// Carga el historial persistido en la instancia materializada (y rastreada) por
    /// EF: así las mutaciones posteriores (Revoke) quedan en el ChangeTracker y sus
    /// transiciones se sincronizan en SaveChanges. Solo para Infrastructure.
    /// </summary>
    internal void LoadHistory(IEnumerable<ConsentTransition> history)
    {
        _history.Clear();
        _history.AddRange(history);
    }

    /// <summary>
    /// Otorgamiento (Doc 13 §2.1 regla 2): crea el registro y su primera transición
    /// <c>Granted</c>. El registro de otorgamiento es inmutable a partir de aquí.
    /// </summary>
    public static ConsentRecord Grant(
        Guid userId,
        Guid? companyId,
        string purpose,
        LegalBasis legalBasis,
        string textVersion,
        ConsentOrigin origin,
        DateTimeOffset grantedAtUtc,
        Guid? evidenceDocumentId = null)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("El titular del consentimiento es obligatorio.", nameof(userId));
        }

        if (string.IsNullOrWhiteSpace(purpose))
        {
            throw new ArgumentException("La finalidad del consentimiento es obligatoria.", nameof(purpose));
        }

        if (string.IsNullOrWhiteSpace(textVersion))
        {
            throw new ArgumentException("La versión exacta del texto aceptado es obligatoria.", nameof(textVersion));
        }

        var consent = new ConsentRecord(ConsentId.From(Guid.CreateVersion7()))
        {
            UserId = userId,
            CompanyId = companyId,
            Purpose = purpose.Trim(),
            LegalBasis = legalBasis,
            TextVersion = textVersion.Trim(),
            GrantedAtUtc = grantedAtUtc,
            Origin = origin,
            Status = ConsentStatus.Active,
            EvidenceDocumentId = evidenceDocumentId,
        };

        consent._history.Add(new ConsentTransition(
            Guid.CreateVersion7(),
            consent.Id.Value,
            FromStatus: null,
            ToStatus: ConsentTransitionStatus.Granted.ToString(),
            grantedAtUtc,
            textVersion,
            origin,
            evidenceDocumentId));

        return consent;
    }

    /// <summary>
    /// Revocación (Doc 13 §2.1 regla 2, constitution §16.2): actualiza el estado vigente
    /// y agrega la transición al historial; NUNCA elimina ni sobrescribe el registro de
    /// otorgamiento ni su evidencia.
    /// </summary>
    public void Revoke(DateTimeOffset revokedAtUtc, string reasonCode, ConsentOrigin origin)
    {
        if (Status == ConsentStatus.Revoked)
        {
            throw new InvalidOperationException(
                $"El consentimiento {Id.Value} ya está revocado; la revocación es idempotente-fail (Privacy.Consent.AlreadyRevoked).");
        }

        if (revokedAtUtc < GrantedAtUtc)
        {
            throw new ArgumentException("La revocación no puede preceder al otorgamiento.", nameof(revokedAtUtc));
        }

        Status = ConsentStatus.Revoked;
        RevokedAt = revokedAtUtc;

        _history.Add(new ConsentTransition(
            Guid.CreateVersion7(),
            Id.Value,
            FromStatus: ConsentStatus.Active.ToString(),
            ToStatus: ConsentTransitionStatus.Revoked.ToString(),
            revokedAtUtc,
            TextVersion,
            origin,
            EvidenceDocumentId,
            string.IsNullOrWhiteSpace(reasonCode) ? null : reasonCode.Trim()));
    }

    /// <summary>Renovación de texto: nueva transición con la versión vigente (Doc 13 §2.1).</summary>
    public void Renew(string newTextVersion, DateTimeOffset renewedAtUtc, ConsentOrigin origin)
    {
        if (Status == ConsentStatus.Revoked)
        {
            throw new InvalidOperationException(
                $"El consentimiento {Id.Value} está revocado; otorgue un ConsentRecord nuevo (Doc 13 §2.1 regla 6).");
        }

        if (string.IsNullOrWhiteSpace(newTextVersion))
        {
            throw new ArgumentException("La nueva versión del texto es obligatoria.", nameof(newTextVersion));
        }

        _history.Add(new ConsentTransition(
            Guid.CreateVersion7(),
            Id.Value,
            FromStatus: Status.ToString(),
            ToStatus: ConsentTransitionStatus.Renewed.ToString(),
            renewedAtUtc,
            newTextVersion,
            origin,
            EvidenceDocumentId));
    }
}

/// <summary>Origen técnico de otorgamiento/revocación (dato de prueba, no PII de contacto).</summary>
public sealed record ConsentOrigin(string? IpAddress, string? UserAgent);

/// <summary>Estados de transición del historial append-only (Doc 13 §2.1).</summary>
public enum ConsentTransitionStatus
{
    Granted,
    Revoked,
    Renewed,
}

/// <summary>
/// Transición histórica inmutable del consentimiento (append-only, Doc 13 §2.1):
/// la revocación es una INSERCIÓN, nunca una actualización de la evidencia.
/// </summary>
public sealed record ConsentTransition(
    Guid TransitionId,
    Guid ConsentId,
    string? FromStatus,
    string ToStatus,
    DateTimeOffset OccurredAtUtc,
    string TextVersion,
    ConsentOrigin Origin,
    Guid? EvidenceDocumentId,
    string? ReasonCode = null);
