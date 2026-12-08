using Cmp.BuildingBlocks.Domain;

namespace Cmp.Modules.Events.Domain;

/// <summary>
/// Identificador fuerte de la suscripción webhook (UUID v7, constitution §24.1).
/// </summary>
public sealed record WebhookSubscriptionId(Guid Value)
{
    public static WebhookSubscriptionId New() => new(Guid.CreateVersion7());
    public static WebhookSubscriptionId From(Guid value) => new(value);
}

/// <summary>
/// Suscripción webhook de un producto (Doc 10 §5.1-§5.2): endpoint HTTPS con secreto
/// HMAC-SHA256 independiente por producto y endpoint (constitution §11.6). El secreto
/// se custodia cifrado (KeyId del Secret Manager, Doc 02 §3.7); nunca en claro.
/// </summary>
public sealed class WebhookSubscription : AggregateRoot<WebhookSubscriptionId>
{
    private WebhookSubscription() : base(default!) { } // EF

    private WebhookSubscription(WebhookSubscriptionId id) : base(id) { }

    /// <summary>Producto suscrito.</summary>
    public Guid ProductId { get; private set; }

    /// <summary>URL destino HTTPS estricta (Doc 10 §5.1 regla 6: rechazar http://).</summary>
    public string TargetUrl { get; private set; } = string.Empty;

    /// <summary>Filtro de eventTypes suscritos; vacío = todos (Doc 10 §5.2).</summary>
    public IReadOnlyList<string> EventTypesFilter { get; private set; } = [];

    /// <summary>Referencia del secreto HMAC activo en el Secret Manager (Doc 10 §5.1).</summary>
    public string SigningSecretKeyId { get; private set; } = string.Empty;

    /// <summary>Secreto anterior aún verificable durante la ventana de rotación (Doc 10 §5.1 regla 4).</summary>
    public string? RotatedSecretKeyId { get; private set; }

    /// <summary>Fin de la ventana de gracia de la clave anterior (UTC).</summary>
    public DateTimeOffset? RotatedSecretExpiresAt { get; private set; }

    /// <summary>Suscripción activa (participa del fan-out).</summary>
    public bool IsActive { get; private set; } = true;

    /// <summary>Creación de la suscripción (UTC).</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>
    /// Registra una suscripción webhook. La URL debe ser HTTPS estricto (Doc 10 §5.1
    /// regla 6); el secreto se entrega ya cifrado por el Secret Manager.
    /// </summary>
    public static WebhookSubscription Create(
        Guid productId,
        string targetUrl,
        IReadOnlyList<string> eventTypesFilter,
        string signingSecretKeyId,
        DateTimeOffset nowUtc)
    {
        if (!Uri.TryCreate(targetUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && !IsLoopback(uri)))
        {
            throw new ArgumentException(
                "La URL del webhook debe ser HTTPS estricto; se rechaza http:// (Doc 10 §5.1 regla 6).",
                nameof(targetUrl));
        }

        if (productId == Guid.Empty)
        {
            throw new ArgumentException("El productId es obligatorio.", nameof(productId));
        }

        if (string.IsNullOrWhiteSpace(signingSecretKeyId))
        {
            throw new ArgumentException("El KeyId del secreto HMAC es obligatorio.", nameof(signingSecretKeyId));
        }

        return new WebhookSubscription(WebhookSubscriptionId.New())
        {
            ProductId = productId,
            TargetUrl = targetUrl,
            EventTypesFilter = eventTypesFilter,
            SigningSecretKeyId = signingSecretKeyId,
            IsActive = true,
            CreatedAt = nowUtc,
        };
    }

    /// <summary>
    /// Rotación de secreto sin downtime (Doc 10 §5.1 regla 4): la clave nueva firma
    /// desde ya; la anterior permanece verificable hasta la expiración de la ventana.
    /// </summary>
    public void RotateSecret(string newSecretKeyId, DateTimeOffset graceWindowEndUtc)
    {
        if (string.IsNullOrWhiteSpace(newSecretKeyId))
        {
            throw new ArgumentException("El KeyId del nuevo secreto es obligatorio.", nameof(newSecretKeyId));
        }

        RotatedSecretKeyId = SigningSecretKeyId;
        RotatedSecretExpiresAt = graceWindowEndUtc;
        SigningSecretKeyId = newSecretKeyId;
    }

    /// <summary>
    /// Indica si la suscripción recibe el eventType dado (filtro vacío = todos).
    /// </summary>
    public bool IsSubscribedTo(string eventType) =>
        IsActive && (EventTypesFilter.Count == 0 || EventTypesFilter.Contains(eventType));

    /// <summary>Desactiva la suscripción (deja de recibir entregas).</summary>
    public void Deactivate() => IsActive = false;

    /// <summary>
    /// Loopback (127.0.0.1/localhost): se permite http SOLO para receptores de
    /// prueba locales; producción exige HTTPS (Doc 10 §5.1 regla 6).
    /// </summary>
    private static bool IsLoopback(Uri uri) =>
        uri.Host is "127.0.0.1" or "localhost" or "[::1]";
}
