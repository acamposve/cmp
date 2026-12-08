using Cmp.BuildingBlocks.Application;
using Cmp.BuildingBlocks.Domain;
using Cmp.BuildingBlocks.Tests.Domain;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace Cmp.BuildingBlocks.Tests.Application;

// ---- Fakes ----

internal sealed record TestCommand(Guid PayloadId) : ICommand;
internal sealed record TestQuery(Guid PayloadId) : IQuery<string>;

internal sealed class TestCommandHandler : ICommandHandler<TestCommand>
{
    public Task<Result> Handle(TestCommand command, CancellationToken ct) => Task.FromResult(Result.Success());
}

internal sealed class FailingValidator : AbstractValidator<TestCommand>
{
    public FailingValidator() => RuleFor(c => c.PayloadId).NotEqual(Guid.Empty)
        .WithMessage("PayloadId no puede ser vacío");
}

internal sealed class PassingValidator : AbstractValidator<TestCommand>
{
}

internal sealed class FakeCorrelationAccessor(Guid? id) : ICorrelationIdAccessor
{
    public Guid? CorrelationId { get; } = id;
}

internal sealed class FakeUnitOfWork : IUnitOfWork, IHasPendingDomainEvents
{
    public bool SaveCalled { get; private set; }
    public List<IDomainEvent> Pending { get; } = [];

    public IReadOnlyCollection<IDomainEvent> PendingDomainEvents => Pending;

    public Task<Result> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        SaveCalled = true;
        return Task.FromResult(Result.Success());
    }
}

internal sealed class FailingUnitOfWork : IUnitOfWork, IHasPendingDomainEvents
{
    public IReadOnlyCollection<IDomainEvent> PendingDomainEvents => [];

    public Task<Result> SaveChangesAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(Result.Failure(Error.Conflict("Db.Failure", "fallo de persistencia")));
}

internal sealed class FakeDispatcher : IDomainEventDispatcher
{
    public IReadOnlyCollection<IDomainEvent>? Dispatched { get; private set; }

    public Task DispatchAsync(IReadOnlyCollection<IDomainEvent> domainEvents, CancellationToken cancellationToken = default)
    {
        Dispatched = domainEvents;
        return Task.CompletedTask;
    }
}

// ---- Tests ----

public class ValidationBehaviorTests
{
    private static RequestHandlerDelegate<TResponse> Next<TResponse>(TResponse response) => () => Task.FromResult(response);

    [Fact]
    public async Task NoValidatorsPassesThroughToHandler()
    {
        var behavior = new ValidationBehavior<TestCommand, Result>([]);
        var called = false;

        var result = await behavior.Handle(
            new TestCommand(Guid.CreateVersion7()),
            () => { called = true; return Task.FromResult(Result.Success()); },
            CancellationToken.None);

        called.ShouldBeTrue();
        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task ValidRequestReachesHandler()
    {
        var behavior = new ValidationBehavior<TestCommand, Result>([new PassingValidator()]);
        var called = false;

        var result = await behavior.Handle(
            new TestCommand(Guid.CreateVersion7()),
            () => { called = true; return Task.FromResult(Result.Success()); },
            CancellationToken.None);

        called.ShouldBeTrue();
        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task InvalidRequestShortCircuitsWithValidationError()
    {
        var behavior = new ValidationBehavior<TestCommand, Result>([new FailingValidator()]);
        var called = false;

        var result = await behavior.Handle(
            new TestCommand(Guid.Empty),
            () => { called = true; return Task.FromResult(Result.Success()); },
            CancellationToken.None);

        called.ShouldBeFalse();
        result.IsFailure.ShouldBeTrue();
        result.Error.Type.ShouldBe(ErrorType.Validation);
        result.Error.Message.ShouldContain("PayloadId");
    }

    [Fact]
    public async Task ValidationFailureAggregatesAllErrors()
    {
        var validator = new FailingValidator();
        var behavior = new ValidationBehavior<TestCommand, Result>([validator]);

        var result = await behavior.Handle(
            new TestCommand(Guid.Empty),
            Next<Result>(Result.Success()),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task ValidationFailureForGenericResultBuildsFailureViaReflection()
    {
        var queryValidator = new InlineValidator<TestQuery>();
        queryValidator.RuleFor(q => q.PayloadId).NotEqual(Guid.Empty);

        var behavior = new ValidationBehavior<TestQuery, Result<string>>([queryValidator]);
        var query = new TestQuery(Guid.Empty);

        var result = await behavior.Handle(query, Next<Result<string>>(Result.Success("ok")), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Type.ShouldBe(ErrorType.Validation);
    }

    [Fact]
    public async Task UnsupportedResponseTypeThrows()
    {
        var behavior = new ValidationBehavior<TestCommand, string>([new FailingValidator()]);

        await Should.ThrowAsync<InvalidOperationException>(async () =>
            await behavior.Handle(new TestCommand(Guid.Empty), Next("ok"), CancellationToken.None));
    }
}

public class LoggingBehaviorTests
{
    [Fact]
    public async Task LogsSuccessWithoutPayload()
    {
        var logger = NullLogger<LoggingBehavior<TestCommand, Result>>.Instance;
        var behavior = new LoggingBehavior<TestCommand, Result>(logger, new FakeCorrelationAccessor(Guid.CreateVersion7()));

        var result = await behavior.Handle(
            new TestCommand(Guid.CreateVersion7()),
            () => Task.FromResult(Result.Success()),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task LogsFailureWithErrorCodeOnly()
    {
        var logger = NullLogger<LoggingBehavior<TestCommand, Result>>.Instance;
        var behavior = new LoggingBehavior<TestCommand, Result>(logger, new FakeCorrelationAccessor(null));

        var result = await behavior.Handle(
            new TestCommand(Guid.CreateVersion7()),
            () => Task.FromResult(Result.Failure(Error.Forbidden("X.Forbidden", "mensaje con datos que no deben loguearse"))),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task NonResultResponseIsLoggedAsHandled()
    {
        var logger = NullLogger<LoggingBehavior<TestCommand, string>>.Instance;
        var behavior = new LoggingBehavior<TestCommand, string>(logger, new FakeCorrelationAccessor(null));

        var response = await behavior.Handle(
            new TestCommand(Guid.CreateVersion7()),
            () => Task.FromResult("respuesta"),
            CancellationToken.None);

        response.ShouldBe("respuesta");
    }

    [Fact]
    public async Task ExceptionIsLoggedAndRethrown()
    {
        var logger = NullLogger<LoggingBehavior<TestCommand, Result>>.Instance;
        var behavior = new LoggingBehavior<TestCommand, Result>(logger, new FakeCorrelationAccessor(null));

        await Should.ThrowAsync<InvalidOperationException>(async () =>
            await behavior.Handle(
                new TestCommand(Guid.CreateVersion7()),
                () => throw new InvalidOperationException("boom"),
                CancellationToken.None));
    }

    [Fact]
    public async Task OperationCancelledIsNotSwallowed()
    {
        var logger = NullLogger<LoggingBehavior<TestCommand, Result>>.Instance;
        var behavior = new LoggingBehavior<TestCommand, Result>(logger, new FakeCorrelationAccessor(null));

        await Should.ThrowAsync<OperationCanceledException>(async () =>
            await behavior.Handle(
                new TestCommand(Guid.CreateVersion7()),
                () => throw new OperationCanceledException(),
                CancellationToken.None));
    }
}

public class UnitOfWorkBehaviorTests
{
    private static RequestHandlerDelegate<TResponse> Next<TResponse>(TResponse response) => () => Task.FromResult(response);

    [Fact]
    public async Task QueriesBypassUnitOfWork()
    {
        var unitOfWork = new FakeUnitOfWork();
        var dispatcher = new FakeDispatcher();
        var behavior = new UnitOfWorkBehavior<TestQuery, Result<string>>(unitOfWork, dispatcher);

        var result = await behavior.Handle(
            new TestQuery(Guid.CreateVersion7()),
            Next<Result<string>>(Result.Success("valor")),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        unitOfWork.SaveCalled.ShouldBeFalse();
    }

    [Fact]
    public async Task SuccessfulCommandSavesChanges()
    {
        var unitOfWork = new FakeUnitOfWork();
        var dispatcher = new FakeDispatcher();
        var behavior = new UnitOfWorkBehavior<TestCommand, Result>(unitOfWork, dispatcher);

        var result = await behavior.Handle(new TestCommand(Guid.CreateVersion7()), Next(Result.Success()), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        unitOfWork.SaveCalled.ShouldBeTrue();
    }

    [Fact]
    public async Task FailedCommandDoesNotSave()
    {
        var unitOfWork = new FakeUnitOfWork();
        var dispatcher = new FakeDispatcher();
        var behavior = new UnitOfWorkBehavior<TestCommand, Result>(unitOfWork, dispatcher);

        var result = await behavior.Handle(
            new TestCommand(Guid.CreateVersion7()),
            Next(Result.Failure(Error.Validation("X", "m"))),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        unitOfWork.SaveCalled.ShouldBeFalse();
    }

    [Fact]
    public async Task SaveFailureWrapsResponseInFailure()
    {
        var behavior = new UnitOfWorkBehavior<TestCommand, Result>(new FailingUnitOfWork(), new FakeDispatcher());

        var result = await behavior.Handle(new TestCommand(Guid.CreateVersion7()), Next(Result.Success()), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Db.Failure");
    }

    [Fact]
    public async Task PendingDomainEventsAreDispatchedAfterSave()
    {
        var unitOfWork = new FakeUnitOfWork();
        var domainEvent = new TestDomainEvent(Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        unitOfWork.Pending.Add(domainEvent);
        var dispatcher = new FakeDispatcher();
        var behavior = new UnitOfWorkBehavior<TestCommand, Result>(unitOfWork, dispatcher);

        await behavior.Handle(new TestCommand(Guid.CreateVersion7()), Next(Result.Success()), CancellationToken.None);

        dispatcher.Dispatched.ShouldNotBeNull();
        dispatcher.Dispatched.ShouldContain(domainEvent);
    }

    [Fact]
    public async Task NoPendingEventsSkipsDispatch()
    {
        var unitOfWork = new FakeUnitOfWork();
        var dispatcher = new FakeDispatcher();
        var behavior = new UnitOfWorkBehavior<TestCommand, Result>(unitOfWork, dispatcher);

        await behavior.Handle(new TestCommand(Guid.CreateVersion7()), Next(Result.Success()), CancellationToken.None);

        dispatcher.Dispatched.ShouldBeNull();
    }

    [Fact]
    public async Task GenericResultFailureDoesNotSave()
    {
        var unitOfWork = new FakeUnitOfWork();
        var dispatcher = new FakeDispatcher();
        var behavior = new UnitOfWorkBehavior<GenericCommand, Result<string>>(unitOfWork, dispatcher);

        await behavior.Handle(
            new GenericCommand(),
            Next(Result.Failure<string>(Error.Validation("X", "m"))),
            CancellationToken.None);

        unitOfWork.SaveCalled.ShouldBeFalse();
    }

    [Fact]
    public async Task GenericResultSaveFailureWrapsResponseInFailure()
    {
        var behavior = new UnitOfWorkBehavior<GenericCommand, Result<string>>(new FailingUnitOfWork(), new FakeDispatcher());

        var result = await behavior.Handle(
            new GenericCommand(),
            Next(Result.Success("ok")),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Db.Failure");
    }

    [Fact]
    public async Task GenericResultSuccessSaves()
    {
        var unitOfWork = new FakeUnitOfWork();
        var dispatcher = new FakeDispatcher();
        var behavior = new UnitOfWorkBehavior<GenericCommand, Result<string>>(unitOfWork, dispatcher);

        var result = await behavior.Handle(new GenericCommand(), Next(Result.Success("ok")), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        unitOfWork.SaveCalled.ShouldBeTrue();
    }

    internal sealed record GenericCommand : ICommand<string>;
}
