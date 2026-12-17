using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Nullean.Entities;

namespace Nullean.Plumb.Tests;

public enum Colour
{
	Red,
	Green
}

[Constraints]
public sealed partial record Widget
{
	public int Id { get; init; }

	[Required(ErrorMessage = "A widget needs a name.")]
	public string Name { get; init; } = "";

	public int Quantity { get; init; }
	public Colour Colour { get; init; }
	public DateOnly? Due { get; init; }
	public bool Active { get; init; }

	public static readonly ConstraintSet<Widget> Rules = Constraints<Widget>
		.Define
		.Must(w => w.Quantity, q => q >= 0, "A quantity is never negative.")
		.Must(w => w.Quantity < 100, "That is a lot of widgets.")
		.Configure(rule => rule.Named("large").WithSeverity(Severity.Warning));
}

public sealed class WidgetService
{
	private readonly Dictionary<int, Widget> _widgets = new() { [1] = new Widget { Id = 1, Name = "First", Quantity = 1 } };

	public int Calls { get; private set; }

	public IReadOnlyList<Widget> All() => [.. _widgets.Values.OrderBy(w => w.Id)];

	public Widget? Find(int id) => _widgets.GetValueOrDefault(id);

	public Widget Add(Widget widget)
	{
		Calls++;
		var added = widget with { Id = _widgets.Keys.Max() + 1 };
		return _widgets[added.Id] = added;
	}

	public Widget? Replace(int id, Widget widget) => _widgets.ContainsKey(id) ? _widgets[id] = widget : null;

	public bool Remove(int id) => _widgets.Remove(id);

	public Result<Widget> Take(int id)
	{
		var result = Widget.Constraints.Apply(_widgets[id], w => w with { Quantity = w.Quantity - 1 });
		if (result is Result<Widget>.Ok ok)
			_widgets[id] = ok.Value;
		return result;
	}

	public Widget Spoil(int id) => Widget.Constraints.ApplyOrThrow(_widgets[id], w => w with { Name = "" });
}

/// <summary>Appends where it ran to a header, so a test can read the order of filters.</summary>
public static class Trace
{
	public static TBuilder Traced<TBuilder>(this TBuilder builder, string name) where TBuilder : IEndpointConventionBuilder =>
		builder.AddEndpointFilter((context, next) =>
		{
			context.HttpContext.Response.Headers.Append("X-Trace", name);
			return next(context);
		});
}

[GenerateClient]
public sealed class WidgetsModule : Module<Widget, int, WidgetService>
{
	/// <summary>Makes the seeds of the current test break a rule.</summary>
	public static readonly AsyncLocal<bool> BreakSeed = new();

	protected override void Configure(ModuleBuilder<Widget, int, WidgetService> f)
	{
		f.List.Use(s => s.All());
		f.Show.Use((s, id) => s.Find(id));
		f.Create.Use((s, widget) => s.Add(widget));
		f.Seed(3, i => new Widget { Name = $"seed {i}", Quantity = BreakSeed.Value ? -1 : i + 1 });
		f.Update.Use((s, id, widget) => s.Replace(id, widget)).Endpoint(e => Named(e.Traced("operation"), "replaceWidget"));
		// the whole handler replaced
		f.Delete.Replace(routes => routes.MapDelete("/{id:int}", RemoveWidget.Handle));

		f.Action("take").Bulk().Use((s, id) => s.Take(id));
		f.Action("spoil").Use((s, id) => s.Spoil(id));
		f.Action("touch").Use((_, _) =>
		{ });
		f.Group(g => g.Traced("module"));
		f.Routes(routes => routes.MapGet("/where", () => WidgetRoutes.Show(2)));
	}

	// WithName, but not on a second mount: a name of one's own has to be unique, which is the app's to see to
	private static void Named(IEndpointConventionBuilder endpoint, string name) =>
		endpoint.Add(builder =>
		{
			if (builder is RouteEndpointBuilder { RoutePattern.RawText: { } route } && !route.StartsWith("/again", StringComparison.Ordinal))
				builder.Metadata.Add(new EndpointNameMetadata(name));
		});
}

public static class RemoveWidget
{
	public static IResult Handle(int id, WidgetService widgets) => widgets.Remove(id) ? Respond.Done() : Respond.NotFound();
}

public sealed record Tag
{
	public int Id { get; init; }
	public string Name { get; init; } = "";
}

public sealed class TagsModule : Module<Tag, int, WidgetService>
{
	protected override void Configure(ModuleBuilder<Tag, int, WidgetService> f)
	{
		f.Show.Use((_, id) => id == 1 ? new Tag { Id = 1, Name = "Urgent" } : null);
		f
			.Delete
			.Use((_, id) => id == 1)
			.Deprecated(
				new DateTimeOffset(2030, 6, 30, 23, 59, 59, TimeSpan.Zero),
				new DateTimeOffset(2029, 1, 1, 0, 0, 0, TimeSpan.Zero),
				new Uri("https://example.com/tags-gone")
			);
	}
}

public sealed record Person
{
	public int Id { get; init; }
	public string Name { get; init; } = "";
}

// the route is the irregular plural of the entity
public sealed class PeopleModule : Module<Person, int, WidgetService>
{
	protected override void Configure(ModuleBuilder<Person, int, WidgetService> f) =>
		f.Show.Use((_, id) => id == 1 ? new Person { Id = 1, Name = "Ada" } : null);
}

public sealed record Gizmo
{
	public int Id { get; init; }
}

// the route is the attribute's
[Module("/contraptions")]
public sealed class GizmosModule : Module<Gizmo, int, WidgetService>
{
	protected override void Configure(ModuleBuilder<Gizmo, int, WidgetService> f) => f.Show.Use((_, id) => id == 1 ? new Gizmo { Id = 1 } : null);
}
