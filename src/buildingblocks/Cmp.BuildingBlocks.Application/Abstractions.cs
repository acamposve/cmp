using Cmp.BuildingBlocks.Domain;

namespace Cmp.BuildingBlocks.Application;

/// <summary>Marcador base de todo comando; permite detectar comandos sin reflexión.</summary>
public interface IBaseCommand;

/// <summary>Comando sin valor de retorno (escritura, Doc 01 §4.1).</summary>
public interface ICommand : IBaseCommand, MediatR.IRequest<Result>;

/// <summary>Comando con valor de retorno (escritura, Doc 01 §4.1).</summary>
public interface ICommand<TResponse> : IBaseCommand, MediatR.IRequest<Result<TResponse>>;

/// <summary>Consulta con valor de retorno (lectura, Doc 01 §4.1).</summary>
public interface IQuery<TResponse> : MediatR.IRequest<Result<TResponse>>;

/// <summary>Handler de un comando sin valor de retorno.</summary>
public interface ICommandHandler<in TCommand> : MediatR.IRequestHandler<TCommand, Result>
    where TCommand : ICommand;

/// <summary>Handler de un comando con valor de retorno.</summary>
public interface ICommandHandler<in TCommand, TResponse> : MediatR.IRequestHandler<TCommand, Result<TResponse>>
    where TCommand : ICommand<TResponse>;

/// <summary>Handler de una consulta.</summary>
public interface IQueryHandler<in TQuery, TResponse> : MediatR.IRequestHandler<TQuery, Result<TResponse>>
    where TQuery : IQuery<TResponse>;
