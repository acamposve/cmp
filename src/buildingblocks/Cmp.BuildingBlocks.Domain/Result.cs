namespace Cmp.BuildingBlocks.Domain;

/// <summary>
/// Patrón Result para operaciones sin valor de retorno. Evita excepciones como
/// control de flujo de negocio; los errores se modelan explícitamente (Doc 01 §4.1).
/// </summary>
public class Result
{
    private readonly Error? _error;

    protected Result(bool isSuccess, Error? error)
    {
        if (isSuccess && error is not null && !ReferenceEquals(error, Error.None))
        {
            throw new InvalidOperationException("Un resultado exitoso no puede contener un error.");
        }

        if (!isSuccess && error is null)
        {
            throw new InvalidOperationException("Un resultado fallido debe contener un error.");
        }

        IsSuccess = isSuccess;
        _error = error;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    /// <summary>Error asociado al fallo. Lanza si el resultado es exitoso.</summary>
    public Error Error => IsSuccess
        ? throw new InvalidOperationException("No se puede acceder al error de un resultado exitoso.")
        : _error!;

    public static Result Success() => new(true, null);

    public static Result Failure(Error error) => new(false, error);

    public static Result<TValue> Success<TValue>(TValue value) => new(value, true, Error.None);

    public static Result<TValue> Failure<TValue>(Error error) => new(default, false, error);

    /// <summary>Combina resultados: devuelve el primero que falla o un éxito conjunto.</summary>
    public static Result FirstFailureOrSuccess(params Result[] results)
    {
        foreach (var result in results)
        {
            if (result.IsFailure)
            {
                return Failure(result.Error);
            }
        }

        return Success();
    }
}

/// <summary>
/// Result con valor. El valor solo es accesible en éxito; el error solo en fallo.
/// </summary>
/// <typeparam name="TValue">Tipo del valor de éxito.</typeparam>
public class Result<TValue> : Result
{
    private readonly TValue? _value;

    protected internal Result(TValue? value, bool isSuccess, Error error)
        : base(isSuccess, isSuccess ? Error.None : error)
    {
        _value = value;
    }

    /// <summary>Valor del resultado. Lanza si el resultado es un fallo.</summary>
    public TValue Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException("No se puede acceder al valor de un resultado fallido.");

    public static implicit operator Result<TValue>(TValue value) => Success(value);

    public static implicit operator Result<TValue>(Error error) => Failure<TValue>(error);
}
