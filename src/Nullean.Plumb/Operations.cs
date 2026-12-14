using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Nullean.Plumb;

/// <summary>The part every operation shares: add to its endpoint, or replace it altogether.</summary>
public abstract class Operation
{
	internal Action<IEndpointRouteBuilder>? Replacement;
	internal List<Action<IEndpointConventionBuilder>> Conventions { get; } = [];
	internal abstract bool HasCall { get; }

	/// <summary>Adds conventions (authorization, filters, rate limits) to the endpoints this operation maps.</summary>
	public Operation Endpoint(Action<IEndpointConventionBuilder> configure)
	{
		Conventions.Add(configure);
		return this;
	}

	/// <summary>Maps your own handler instead: nothing conventional is mapped for this operation, so validation and antiforgery are yours too.</summary>
	public void Replace(Action<IEndpointRouteBuilder> map) => Replacement = map;
}

public sealed class ListOperation<T, TService> : Operation where T : class where TService : class
{
	internal Func<TService, CancellationToken, ValueTask<IReadOnlyList<T>>>? Call;
	internal override bool HasCall => Call is not null;

	public ListOperation<T, TService> Use(Func<TService, IReadOnlyList<T>> call) => UseAsync((s, _) => new(call(s)));

	public ListOperation<T, TService> UseAsync(Func<TService, CancellationToken, ValueTask<IReadOnlyList<T>>> call)
	{
		Call = call;
		return this;
	}
}

public sealed class ShowOperation<T, TId, TService> : Operation where T : class where TService : class
{
	internal Func<TService, TId, CancellationToken, ValueTask<T?>>? Call;
	internal override bool HasCall => Call is not null;

	/// <summary>Null is a 404.</summary>
	public ShowOperation<T, TId, TService> Use(Func<TService, TId, T?> call) => UseAsync((s, id, _) => new(call(s, id)));

	public ShowOperation<T, TId, TService> UseAsync(Func<TService, TId, CancellationToken, ValueTask<T?>> call)
	{
		Call = call;
		return this;
	}
}

public sealed class CreateOperation<T, TService> : Operation where T : class where TService : class
{
	internal Func<TService, T, CancellationToken, ValueTask<object?>>? Call;
	internal override bool HasCall => Call is not null;

	/// <summary>The call returns what was stored, with the id the service gave it.</summary>
	public CreateOperation<T, TService> Use(Func<TService, T, T> call) => Set((s, v, _) => new(call(s, v)));

	public CreateOperation<T, TService> UseResult(Func<TService, T, Result<T>> call) => Set((s, v, _) => new(call(s, v)));

	public CreateOperation<T, TService> UseAsync(Func<TService, T, CancellationToken, ValueTask<T>> call) =>
		Set(async (s, v, c) => await call(s, v, c).ConfigureAwait(false));

	private CreateOperation<T, TService> Set(Func<TService, T, CancellationToken, ValueTask<object?>> call)
	{
		Call = call;
		return this;
	}
}

public sealed class UpdateOperation<T, TId, TService> : Operation where T : class where TService : class
{
	internal Func<TService, TId, T, CancellationToken, ValueTask<object?>>? Call;
	internal override bool HasCall => Call is not null;

	/// <summary>Null is a 404.</summary>
	public UpdateOperation<T, TId, TService> Use(Func<TService, TId, T, T?> call) => Set((s, id, v, _) => new(call(s, id, v)));

	public UpdateOperation<T, TId, TService> UseResult(Func<TService, TId, T, Result<T>> call) => Set((s, id, v, _) => new(call(s, id, v)));

	public UpdateOperation<T, TId, TService> UseAsync(Func<TService, TId, T, CancellationToken, ValueTask<T?>> call) =>
		Set(async (s, id, v, c) => await call(s, id, v, c).ConfigureAwait(false));

	private UpdateOperation<T, TId, TService> Set(Func<TService, TId, T, CancellationToken, ValueTask<object?>> call)
	{
		Call = call;
		return this;
	}
}

public sealed class DeleteOperation<TId, TService> : Operation where TService : class
{
	internal Func<TService, TId, CancellationToken, ValueTask<bool>>? Call;
	internal override bool HasCall => Call is not null;

	/// <summary>False is a 404.</summary>
	public DeleteOperation<TId, TService> Use(Func<TService, TId, bool> call) => UseAsync((s, id, _) => new(call(s, id)));

	public DeleteOperation<TId, TService> UseAsync(Func<TService, TId, CancellationToken, ValueTask<bool>> call)
	{
		Call = call;
		return this;
	}
}

/// <summary>
/// An operation that is not CRUD. What the call returns decides the answer: <c>false</c> or <c>null</c> is a 404; nothing or <c>true</c> is a
/// 204; a value is a 200; a <see cref="Result{T}"/> or <see cref="ApplyOutcome{T}"/> is its value or a 400. A browser is redirected instead.
/// </summary>
public abstract class ActionOperation<TId, TService>(string name) : Operation where TService : class
{
	public string Name { get; } = name;
	internal virtual bool OnCollection => false;
	internal virtual ParameterInfo? InputParameter => null;
	internal override bool HasCall => true;
}

public sealed class ItemAction<TId, TService>(string name) : ActionOperation<TId, TService>(name) where TService : class
{
	internal Func<TService, TId, CancellationToken, ValueTask<object?>>? Call;

	public ItemAction<TId, TService> Use(Action<TService, TId> call) =>
		Set((s, id, _) =>
		{
			call(s, id);
			return new(true);
		});

	public ItemAction<TId, TService> Use<TResult>(Func<TService, TId, TResult> call) => Set((s, id, _) => new(call(s, id)));

	public ItemAction<TId, TService> UseAsync<TResult>(Func<TService, TId, CancellationToken, ValueTask<TResult>> call) =>
		Set(async (s, id, c) => await call(s, id, c).ConfigureAwait(false));

	private ItemAction<TId, TService> Set(Func<TService, TId, CancellationToken, ValueTask<object?>> call)
	{
		Call = call;
		return this;
	}
}

public sealed class InputAction<TInput, TId, TService>(string name) : ActionOperation<TId, TService>(
	name
), IInputAction<TId, TService> where TInput : class where TService : class
{
	private Func<TService, TId, TInput, CancellationToken, ValueTask<object?>>? _call;

	internal override ParameterInfo InputParameter => BodyShape<TInput>.Parameter;

	public InputAction<TInput, TId, TService> Use(Action<TService, TId, TInput> call) =>
		Set((s, id, i, _) =>
		{
			call(s, id, i);
			return new(true);
		});

	public InputAction<TInput, TId, TService> Use<TResult>(Func<TService, TId, TInput, TResult> call) => Set((s, id, i, _) => new(call(s, id, i)));

	public InputAction<TInput, TId, TService> UseAsync<TResult>(Func<TService, TId, TInput, CancellationToken, ValueTask<TResult>> call) =>
		Set(async (s, id, i, c) => await call(s, id, i, c).ConfigureAwait(false));

	private InputAction<TInput, TId, TService> Set(Func<TService, TId, TInput, CancellationToken, ValueTask<object?>> call)
	{
		_call = call;
		return this;
	}

	Task IInputAction<TId, TService>.RunAsync(IInputRunner<TId, TService> runner) => runner.RunAsync(_call!);
}

// lets the mapper reach TInput without reflection
internal interface IInputAction<TId, TService> where TService : class
{
	Task RunAsync(IInputRunner<TId, TService> runner);
}

internal interface IInputRunner<TId, TService> where TService : class
{
	Task RunAsync<TInput>(Func<TService, TId, TInput, CancellationToken, ValueTask<object?>> call) where TInput : class;
}

public sealed class CollectionAction<TId, TService>(string name) : ActionOperation<TId, TService>(name) where TService : class
{
	internal Func<TService, CancellationToken, ValueTask<object?>>? Call;
	internal override bool OnCollection => true;

	public CollectionAction<TId, TService> Use(Action<TService> call) =>
		Set((s, _) =>
		{
			call(s);
			return new(true);
		});

	public CollectionAction<TId, TService> Use<TResult>(Func<TService, TResult> call) => Set((s, _) => new(call(s)));

	public CollectionAction<TId, TService> UseAsync<TResult>(Func<TService, CancellationToken, ValueTask<TResult>> call) =>
		Set(async (s, c) => await call(s, c).ConfigureAwait(false));

	private CollectionAction<TId, TService> Set(Func<TService, CancellationToken, ValueTask<object?>> call)
	{
		Call = call;
		return this;
	}
}

// a ParameterInfo of a given type, for ApiExplorer: it describes a body by the parameter that would have bound it
internal static class BodyShape<TValue> where TValue : class
{
	public static ParameterInfo Parameter { get; } = ((Action<TValue>)Body).Method.GetParameters()[0];

	private static void Body(TValue body)
	{ }
}
