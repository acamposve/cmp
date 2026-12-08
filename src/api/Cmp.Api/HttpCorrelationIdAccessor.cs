using Cmp.BuildingBlocks.Application;

namespace Cmp.Api;

/// <summary>
/// Acceso al CorrelationId de la operación HTTP en curso (Doc 09 §6.3): lo lee del
/// header X-Correlation-Id o genera uno nuevo por request. Scoped por request.
/// </summary>
public sealed class HttpCorrelationIdAccessor(IHttpContextAccessor httpContextAccessor) : ICorrelationIdAccessor
{
    public const string HeaderName = "X-Correlation-Id";

    public Guid? CorrelationId
    {
        get
        {
            var context = httpContextAccessor.HttpContext;
            if (context is null)
            {
                return null;
            }

            if (context.Items.TryGetValue("__correlationId", out var cached) && cached is Guid guid)
            {
                return guid;
            }

            if (Guid.TryParse(context.Request.Headers[HeaderName].ToString(), out var fromHeader))
            {
                context.Items["__correlationId"] = fromHeader;
                return fromHeader;
            }

            var generated = Guid.CreateVersion7();
            context.Items["__correlationId"] = generated;
            return generated;
        }
    }
}
