using Microsoft.AspNetCore.Routing;

namespace Nullean.Plumb;

/// <summary>What a module declares. Every operation is off until it is given a call with <c>Use</c>, <c>UseAsync</c> or <c>Replace</c>.</summary>
public sealed partial class ModuleBuilder<T, TId, TService> where T : class where TId : notnull where TService : class
{
	internal ModuleBuilder()
	{ }

	public ListOperation<T, TService> List { get; } = new();

	public ShowOperation<T, TId, TService> Show { get; } = new();

	public CreateOperation<T, TService> Create { get; } = new();

	public UpdateOperation<T, TId, TService> Update { get; } = new();

	/// <summary>
	/// <c>PATCH /{route}/{id}</c>: a change to part of the record, sent as a JSON Merge Patch (RFC 7396). The service is given a <see cref="Patch{T}"/>:
	/// the stored record with the patch applied, and which members were sent. Versions, <c>When</c>, <c>Authorize</c> and the record's rules work as for
	/// <see cref="Update"/>, whose <c>When</c> and <c>Authorize</c> apply to a patch as well. JSON only: forms have no PATCH. Needs Show.
	/// </summary>
	public PatchOperation<T, TId, TService> Patch { get; } = new();

	public DeleteOperation<T, TId, TService> Delete { get; } = new();

	internal Func<T, string>? VersionOf { get; private set; }

	/// <summary>
	/// What changes every time the item does. Show answers it as an ETag, and update and delete must send it back (<c>If-Match</c>, or the
	/// hidden field of a form): 412 when the item has changed since, 428 when nothing was sent. The service is given it as
	/// <see cref="RequestContext.ExpectedVersion"/> and has to compare and write in one step; refusing with <see cref="Problems.Conflict"/> is a 409.
	/// </summary>
	public void Version<TVersion>(Func<T, TVersion> select) where TVersion : notnull =>
		VersionOf = item => Convert.ToString(select(item), System.Globalization.CultureInfo.InvariantCulture) ?? "";

	public EventsOperation<T, TService> Events { get; } = new();

	/// <summary>Many rows in one request, as CSV or newline-delimited JSON: <c>POST /{route}/import</c>. See <see cref="ImportOperation{T, TService}"/>. Needs Create.</summary>
	public ImportOperation<T, TService> Import { get; } = new();

	/// <summary>
	/// What <c>app.MapSitemap()</c> lists of this module: its list page, and the page of each item <c>Use</c> yields. Only a module whose route has no
	/// parameters of its own can be in the sitemap.
	/// </summary>
	public SitemapOperation<T, TService> Sitemap { get; } = new();

	internal List<ActionOperation<TId, TService>> Actions { get; } = [];
	internal List<DownloadOperation<T, TId, TService>> Downloads { get; } = [];
	internal List<Action<IEndpointRouteBuilder>> CustomRoutes { get; } = [];
	internal List<Action<RouteGroupBuilder>> GroupConventions { get; } = [];

	/// <summary><c>POST /{route}/{id}/{name}</c>. The name must be a literal: the generator reads it to write the typed route.</summary>
	public ItemAction<T, TId, TService> Action(string name)
	{
		var action = new ItemAction<T, TId, TService>(name);
		Actions.Add(action);
		return action;
	}

	/// <summary><c>POST /{route}/{id}/{name}</c> with a typed body, validated against <typeparamref name="TInput"/>'s constraints.</summary>
	public InputAction<T, TInput, TId, TService> Action<TInput>(string name) where TInput : class
	{
		var action = new InputAction<T, TInput, TId, TService>(name);
		Actions.Add(action);
		return action;
	}

	/// <summary>
	/// The actions of a state machine: <paramref name="state"/> says which state an item is in, and each action is possible only where
	/// <paramref name="machine"/> permits its trigger. Needs Show, which loads the item.
	/// </summary>
	public MachineActions<T, TId, TService, TState, TTrigger> Machine<TState, TTrigger>(
		StateMachine<TState, TTrigger> machine,
		Func<T, TState> state
	) where TState : notnull where TTrigger : notnull => new(this, machine, state);

	/// <summary><c>POST /{route}/{name}</c>, about the whole collection.</summary>
	public CollectionAction<TId, TService> CollectionAction(string name)
	{
		var action = new CollectionAction<TId, TService>(name);
		Actions.Add(action);
		return action;
	}

	/// <summary><c>POST /{route}/{id}/{name}</c>, the body read as it arrives. The name must be a literal.</summary>
	public UploadAction<T, TId, TService> Upload(string name)
	{
		var action = new UploadAction<T, TId, TService>(name);
		Actions.Add(action);
		return action;
	}

	/// <summary><c>GET /{route}/{id}/{name}</c>: a file of the item. The name must be a literal.</summary>
	public DownloadOperation<T, TId, TService> Download(string name)
	{
		var download = new DownloadOperation<T, TId, TService>(name);
		Downloads.Add(download);
		return download;
	}

	internal bool Once { get; private set; }

	/// <summary>Create and every action of this module honour an <c>Idempotency-Key</c>. Uploads do not: their body is not kept.</summary>
	public void Idempotent() => Once = true;

	/// <summary>Anything else: ordinary minimal API calls under the module's route.</summary>
	public void Routes(Action<IEndpointRouteBuilder> map) => CustomRoutes.Add(map);

	/// <summary>Conventions and endpoint filters for every route of this module.</summary>
	public void Group(Action<RouteGroupBuilder> configure) => GroupConventions.Add(configure);
}
