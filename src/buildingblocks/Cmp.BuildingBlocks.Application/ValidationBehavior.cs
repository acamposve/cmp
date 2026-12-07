using System.Reflection;
using FluentValidation;
using MediatR;
using Cmp.BuildingBlocks.Domain;

namespace Cmp.BuildingBlocks.Application;

/// <summary>
/// Behavior de validación automática de entrada con FluentValidation antes de
/// ejecutar el handler (W0-T2). Un fallo de validación corta el pipeline y
/// devuelve <see cref="ErrorType.Validation"/> sin llegar al handler.
/// </summary>
/// <typeparam name="TRequest">Tipo de comando/consulta.</typeparam>
/// <typeparam name="TResponse">Tipo del valor de respuesta.</typeparam>
public sealed class ValidationBehavior<TRequest, TResponse>(IEnumerable<IValidator<TRequest>> validators)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private readonly IEnumerable<IValidator<TRequest>> _validators = validators;

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        if (!_validators.Any())
        {
            return await next().ConfigureAwait(false);
        }

        var context = new ValidationContext<TRequest>(request);

        var failures = (await Task.WhenAll(
                _validators.Select(v => v.ValidateAsync(context, cancellationToken))))
            .SelectMany(r => r.Errors)
            .Where(f => f is not null)
            .ToList();

        if (failures.Count != 0)
        {
            var message = string.Join("; ", failures.Select(f => f.ErrorMessage));
            return CreateValidationFailure(message);
        }

        return await next().ConfigureAwait(false);
    }

    private static TResponse CreateValidationFailure(string message)
    {
        var error = Error.Validation("Common.Validation", message);

        var responseType = typeof(TResponse);

        if (responseType == typeof(Result))
        {
            return (TResponse)(object)Result.Failure(error);
        }

        if (responseType.IsGenericType && responseType.GetGenericTypeDefinition() == typeof(Result<>))
        {
            var valueArgument = responseType.GetGenericArguments()[0];
            var failureMethod = typeof(Result)
                .GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(m => m.Name == nameof(Result.Failure) && m.IsGenericMethod)
                .MakeGenericMethod(valueArgument);

            return (TResponse)failureMethod.Invoke(null, [error])!;
        }

        throw new InvalidOperationException(
            $"El tipo de respuesta {responseType.Name} no es un Result soportado por ValidationBehavior.");
    }
}
