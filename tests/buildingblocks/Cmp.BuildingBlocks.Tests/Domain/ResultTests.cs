using Cmp.BuildingBlocks.Domain;
using Shouldly;
using Xunit;

namespace Cmp.BuildingBlocks.Tests.Domain;

public class ErrorTests
{
    [Fact]
    public void ValidationFactorySetsTypeAndFields()
    {
        var error = Error.Validation("Companies.TaxId.Invalid", "RUT inválido");

        error.Type.ShouldBe(ErrorType.Validation);
        error.Code.ShouldBe("Companies.TaxId.Invalid");
        error.Message.ShouldBe("RUT inválido");
    }

    [Theory]
    [InlineData(ErrorType.Validation)]
    [InlineData(ErrorType.NotFound)]
    [InlineData(ErrorType.Conflict)]
    [InlineData(ErrorType.Unauthorized)]
    [InlineData(ErrorType.Forbidden)]
    [InlineData(ErrorType.IntegrityViolation)]
    public void AllErrorTypesHaveFactory(ErrorType type)
    {
        Error error = type switch
        {
            ErrorType.Validation => Error.Validation("c", "m"),
            ErrorType.NotFound => Error.NotFound("c", "m"),
            ErrorType.Conflict => Error.Conflict("c", "m"),
            ErrorType.Unauthorized => Error.Unauthorized("c", "m"),
            ErrorType.Forbidden => Error.Forbidden("c", "m"),
            ErrorType.IntegrityViolation => Error.IntegrityViolation("c", "m"),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };

        error.Type.ShouldBe(type);
    }

    [Fact]
    public void ErrorsWithSameDataAreEqual()
    {
        var a = Error.NotFound("X.NotFound", "no existe");
        var b = Error.NotFound("X.NotFound", "no existe");

        a.ShouldBe(b);
    }

    [Fact]
    public void ToStringIncludesTypeCodeAndMessage()
    {
        var error = Error.Conflict("Licenses.AlreadyActive", "ya activa");

        error.ToString().ShouldContain("[Conflict]");
        error.ToString().ShouldContain("Licenses.AlreadyActive");
        error.ToString().ShouldContain("ya activa");
    }

    [Fact]
    public void NoneHasEmptyCodeAndMessage()
    {
        Error.None.Code.ShouldBeEmpty();
        Error.None.Message.ShouldBeEmpty();
    }
}

public class ResultTests
{
    [Fact]
    public void SuccessHasNoError()
    {
        var result = Result.Success();

        result.IsSuccess.ShouldBeTrue();
        result.IsFailure.ShouldBeFalse();
        Should.Throw<InvalidOperationException>(() => _ = result.Error);
    }

    [Fact]
    public void FailureCarriesError()
    {
        var error = Error.Conflict("X.Conflict", "conflicto");
        var result = Result.Failure(error);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(error);
        result.Error.Type.ShouldBe(ErrorType.Conflict);
    }

    [Fact]
    public void CannotCreateSuccessWithError()
    {
        var error = Error.Validation("X", "m");

        Should.Throw<InvalidOperationException>(() => new SuccessResultStub(error));
    }

    [Fact]
    public void CannotCreateFailureWithoutError()
    {
        Should.Throw<InvalidOperationException>(() => new FailureWithoutErrorStub());
    }

    [Fact]
    public void GenericSuccessExposesValue()
    {
        var result = Result.Success(42);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(42);
    }

    [Fact]
    public void GenericFailureThrowsOnValueAccess()
    {
        var result = Result.Failure<int>(Error.NotFound("X.NotFound", "no existe"));

        result.IsFailure.ShouldBeTrue();
        Should.Throw<InvalidOperationException>(() => _ = result.Value);
    }

    [Fact]
    public void ImplicitConversionFromValueWrapsSuccess()
    {
        Result<string> result = "hola";

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe("hola");
    }

    [Fact]
    public void ImplicitConversionFromErrorWrapsFailure()
    {
        Result<string> result = Error.Validation("X.Validation", "m");

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("X.Validation".Replace("X.Validation", "X.Validation"));
    }

    [Fact]
    public void FirstFailureOrSuccessReturnsSuccessWhenAllSucceed()
    {
        var result = Result.FirstFailureOrSuccess(Result.Success(), Result.Success());

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void FirstFailureOrSuccessReturnsFirstFailure()
    {
        var first = Error.Validation("A", "a");
        var second = Error.Conflict("B", "b");

        var result = Result.FirstFailureOrSuccess(Result.Success(), Result.Failure(first), Result.Failure(second));

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("A");
    }

    [Fact]
    public void ValueTypesWorkAsGenericValue()
    {
        var result = Result.Failure<DateTimeOffset>(Error.Conflict("X", "m"));

        result.IsFailure.ShouldBeTrue();
    }

    // Stubs para ejercitar los constructores protegidos
    private sealed class SuccessResultStub(Error error) : Result(true, error);

    private sealed class FailureWithoutErrorStub() : Result(false, null);
}
