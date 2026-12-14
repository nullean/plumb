using System.Text.Json.Serialization;

namespace Nullean.Plumb.Tests;

[JsonDerivedType(typeof(Circle), "circle")]
[JsonDerivedType(typeof(Label), "label")]
[JsonDerivedType(typeof(Divider), "divider")]
public abstract record Shape
{
	public string Colour { get; init; } = "black";
}

[Constraints]
public sealed partial record Circle : Shape
{
	public int Radius { get; init; } = 1;

	// no input edits it: it must survive an edit of its row
	public Uri? Source { get; init; }

	public static readonly ConstraintSet<Circle> Rules = Constraints<Circle>.Define.Must(c => c.Radius, r => r > 0, "A circle has a radius.");
}

public sealed record Label : Shape
{
	public string Text { get; init; } = "";
}

/// <summary>A type with nothing of its own to fill in.</summary>
public sealed record Divider : Shape;

/// <summary>Not named by the attributes, so no form has fields for it.</summary>
public sealed record Stray : Shape;

public sealed record Drawing
{
	public int Id { get; init; }
	public string Name { get; init; } = "";
	public IReadOnlyList<Shape> Shapes { get; init; } = [];
}

public sealed class DrawingStore
{
	public Drawing Stored { get; set; } = new()
	{
		Id = 1,
		Name = "Logo",
		Shapes = [new Circle { Radius = 3, Colour = "red", Source = new Uri("https://example.test/c") }, new Label { Text = "Hi" },]
	};

	public Drawing Save(Drawing drawing) => Stored = drawing;
}

public sealed class DrawingsModule : Module<Drawing, int, DrawingStore>
{
	protected override void Configure(ModuleBuilder<Drawing, int, DrawingStore> f)
	{
		f.Show.Use((s, id) => id == 1 ? s.Stored : null);
		f.Create.Use((s, drawing) => s.Save(drawing with { Id = 1 }));
		f.Update.Use((s, _, drawing) => s.Save(drawing));
	}
}
