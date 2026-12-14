using Microsoft.AspNetCore.Routing;

namespace Nullean.Plumb;

/// <summary>What a module declares. Every operation is off until it is given a call with <c>Use</c>, <c>UseAsync</c> or <c>Replace</c>.</summary>
public sealed class ModuleBuilder<T, TId, TService> where T : class where TId : IParsable<TId> where TService : class
{
	internal ModuleBuilder()
	{ }

	public ListOperation<T, TService> List { get; } = new();

	public ShowOperation<T, TId, TService> Show { get; } = new();

	public CreateOperation<T, TService> Create { get; } = new();

	public UpdateOperation<T, TId, TService> Update { get; } = new();

	public DeleteOperation<TId, TService> Delete { get; } = new();

	internal List<ActionOperation<TId, TService>> Actions { get; } = [];
	internal List<Action<IEndpointRouteBuilder>> CustomRoutes { get; } = [];
	internal List<Action<RouteGroupBuilder>> GroupConventions { get; } = [];

	/// <summary><c>POST /{route}/{id}/{name}</c>. The name must be a literal: the generator reads it to write the typed route.</summary>
	public ItemAction<TId, TService> Action(string name)
	{
		var action = new ItemAction<TId, TService>(name);
		Actions.Add(action);
		return action;
	}

	/// <summary><c>POST /{route}/{id}/{name}</c> with a typed body, validated against <typeparamref name="TInput"/>'s constraints.</summary>
	public InputAction<TInput, TId, TService> Action<TInput>(string name) where TInput : class
	{
		var action = new InputAction<TInput, TId, TService>(name);
		Actions.Add(action);
		return action;
	}

	/// <summary><c>POST /{route}/{name}</c>, about the whole collection.</summary>
	public CollectionAction<TId, TService> CollectionAction(string name)
	{
		var action = new CollectionAction<TId, TService>(name);
		Actions.Add(action);
		return action;
	}

	/// <summary>Anything else: ordinary minimal API calls under the module's route.</summary>
	public void Routes(Action<IEndpointRouteBuilder> map) => CustomRoutes.Add(map);

	/// <summary>Conventions and endpoint filters for every route of this module.</summary>
	public void Group(Action<RouteGroupBuilder> configure) => GroupConventions.Add(configure);
}
