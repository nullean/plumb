using System.Runtime.CompilerServices;
using System.Text;

namespace Nullean.Plumb.Tests;

public sealed record Caller
{
	public int Id { get; init; }
	public string Name { get; init; } = "";
}

public sealed record CallerQuery
{
	public string? Q { get; init; }
}

public sealed record Buffered
{
	public int Id { get; init; }
}

public sealed record Streamed
{
	public int Id { get; init; }
}

public sealed record Waited
{
	public int Id { get; init; }
}

public sealed record Trickled
{
	public int Id { get; init; }
}

/// <summary>Says back what each call was told about the request.</summary>
public sealed class CallerStore
{
	public static string Describe(RequestContext request) =>
		$"{request.User.Identity?.Name ?? "nobody"} {request.Headers["x-tenant"]} {request.Cookies["theme"]}".Trim();

	public static Caller Seen(RequestContext request) => new() { Id = 1, Name = Describe(request) };

	public static async IAsyncEnumerable<TItem> One<TItem>(TItem item, [EnumeratorCancellation] CancellationToken cancellation = default)
	{
		await Task.Yield();
		cancellation.ThrowIfCancellationRequested();
		yield return item;
	}

	public static Download File(RequestContext request) => Download.Stream(new MemoryStream(Encoding.UTF8.GetBytes(Describe(request))), "text/plain");
}

public sealed class CallersModule : Module<Caller, int, CallerStore>
{
	protected override void Configure(ModuleBuilder<Caller, int, CallerStore> f)
	{
		f.List.Query<CallerQuery>().UsePaged((_, _, request) => new Paged<Caller>([CallerStore.Seen(request)]));
		f.Show.Use((_, _, request) =>
		{
			request.ResponseHeaders["X-Seen-By"] = CallerStore.Describe(request);
			request.ResponseCookies.Append("seen", "yes");
			return CallerStore.Seen(request);
		});
		f.Download("mine").Use((_, _, request) => CallerStore.File(request));
		f.Download("later").UseAsync((_, _, request, _) => ValueTask.FromResult<Download?>(CallerStore.File(request)));
		f.Download("guarded").When((_, request) => request.Headers.ContainsKey("X-Tenant")).Use((_, _, request) => CallerStore.File(request));
		f.Upload("guarded-upload").When((_, request) => request.Headers.ContainsKey("X-Tenant")).UseAsync((_, _, _, _) => ValueTask.FromResult(true));
		f.Upload("seen").UseAsync((_, _, _, request, _) => ValueTask.FromResult(CallerStore.Seen(request)));
	}
}

// each list overload needs a module of its own: a module has one list
public sealed class BufferedModule : Module<Buffered, int, CallerStore>
{
	protected override void Configure(ModuleBuilder<Buffered, int, CallerStore> f) =>
		f
			.List
			.Query<CallerQuery>()
			.UseAsync((_, _, request, _) =>
			{
				request.ResponseHeaders["X-Seen-By"] = CallerStore.Describe(request);
				return ValueTask.FromResult<IReadOnlyList<Buffered>>([new Buffered { Id = 1 }]);
			});
}

public sealed class WaitedModule : Module<Waited, int, CallerStore>
{
	protected override void Configure(ModuleBuilder<Waited, int, CallerStore> f) =>
		f
			.List
			.Query<CallerQuery>()
			.UsePagedAsync((_, _, request, _) =>
			{
				request.ResponseHeaders["X-Seen-By"] = CallerStore.Describe(request);
				return ValueTask.FromResult(new Paged<Waited>([new Waited { Id = 1 }]));
			});
}

public sealed class StreamedModule : Module<Streamed, int, CallerStore>
{
	protected override void Configure(ModuleBuilder<Streamed, int, CallerStore> f) =>
		f.List.UseStream((_, request, cancellation) =>
		{
			request.ResponseHeaders["X-Seen-By"] = CallerStore.Describe(request);
			return CallerStore.One(new Streamed { Id = 1 }, cancellation);
		});
}

public sealed class TrickledModule : Module<Trickled, int, CallerStore>
{
	protected override void Configure(ModuleBuilder<Trickled, int, CallerStore> f) =>
		f
			.List
			.Query<CallerQuery>()
			.UseStream((_, _, request, cancellation) =>
			{
				request.ResponseHeaders["X-Seen-By"] = CallerStore.Describe(request);
				return CallerStore.One(new Trickled { Id = 1 }, cancellation);
			});
}
