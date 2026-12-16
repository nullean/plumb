using System.ComponentModel.DataAnnotations;
using System.Runtime.CompilerServices;
using Nullean.Entities;

namespace Nullean.Plumb.Tests;

public sealed record Book
{
	public int Id { get; init; }
	public string Title { get; init; } = "";
}

public sealed record Reading
{
	public int Id { get; init; }
}

[Flags]
public enum Access
{
	None = 0,
	Read = 1,
	Write = 2,
	Admin = 4
}

public enum Shelf
{
	Front,
	Back
}

[Constraints]
public sealed partial record BookQuery
{
	public string? Q { get; init; }
	public int Size { get; init; } = 2;
	public string? Cursor { get; init; }
	public Colour? Colour { get; init; }
	public string[] Tag { get; init; } = [];

	[AllowedValues("fiction", "poetry")]
	public string[] Genre { get; init; } = [];

	public Access Access { get; init; }

	/// <summary>An enum nothing but the query names, so the app's JSON context does not know it.</summary>
	public Shelf Shelf { get; init; }

	public static readonly ConstraintSet<BookQuery> Rules = Constraints<BookQuery>.Define.Must(
		q => q.Size,
		size => size is > 0 and <= 10,
		"A page holds 1 to 10 books."
	);
}

public sealed class BookStore
{
	private static readonly Book[] Books = [new() { Id = 1, Title = "Emma" }, new() { Id = 2, Title = "Dune" }, new() { Id = 3, Title = "Ulysses" }];

	public BookQuery? Asked { get; private set; }

	public string? By { get; private set; }

	/// <summary>Lets a test hold a stream open between items.</summary>
	public TaskCompletionSource Release { get; } = new();

	public Paged<Book> Page(BookQuery query)
	{
		Asked = query;
		var from = int.Parse(query.Cursor ?? "0", System.Globalization.CultureInfo.InvariantCulture);
		var page = Books.Skip(from).Take(query.Size).ToArray();
		return new Paged<Book>(page, from + page.Length < Books.Length ? $"{from + page.Length}" : null);
	}

	public Book? Find(int id, RequestContext request)
	{
		By = request.User.Identity?.Name ?? "nobody";
		return Books.FirstOrDefault(b => b.Id == id);
	}

	public async IAsyncEnumerable<Reading> Readings([EnumeratorCancellation] CancellationToken cancellation)
	{
		yield return new Reading { Id = 1 };
		await Release.Task.WaitAsync(cancellation);
		yield return new Reading { Id = 2 };
	}
}

[GenerateClient]
public sealed class BooksModule : Module<Book, int, BookStore>
{
	protected override void Configure(ModuleBuilder<Book, int, BookStore> f)
	{
		f.List.Query<BookQuery>().UsePaged((s, query) => s.Page(query));
		f.Show.Use((s, id, request) => s.Find(id, request));
	}
}

[GenerateClient]
public sealed class ReadingsModule : Module<Reading, int, BookStore>
{
	protected override void Configure(ModuleBuilder<Reading, int, BookStore> f) => f.List.UseStream((s, cancellation) => s.Readings(cancellation));
}
