using System.Text.Json.Serialization;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Tests;

public sealed record Article : IHasPageMeta
{
	public int Id { get; init; }

	public string Headline { get; init; } = "";

	[JsonIgnore]
	public PageMeta? Meta { get; init; }
}

public sealed class ArticleStore
{
	/// <summary>What <c>/articles/1</c> is, as a test sets it.</summary>
	public Article? Current { get; set; }

	/// <summary>What the sitemap lists.</summary>
	public List<Article> Published { get; } = [];

	public Article? Find(int id) => id == 1 ? Current : null;

	public async IAsyncEnumerable<Article> Listed([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellation)
	{
		foreach (var article in Published.ToArray())
		{
			await Task.Yield();
			cancellation.ThrowIfCancellationRequested();
			yield return article;
		}
	}
}

public sealed class ArticlesModule : Module<Article, int, ArticleStore>
{
	protected override void Configure(ModuleBuilder<Article, int, ArticleStore> f)
	{
		f
			.List
			.Use(s => s.Published)
			.Feed("Articles", a => a.Headline, a => new DateTimeOffset(2026, 1, a.Id, 0, 0, 0, TimeSpan.Zero), a => a.Meta?.Description);
		f.Show.Use((s, id) => s.Find(id));
		f
			.Sitemap
			.Use((s, cancellation) => s.Listed(cancellation))
			.LastModified(a => a.Id > 0 && a.Id < 28 ? new DateTimeOffset(2026, 1, a.Id, 0, 0, 0, TimeSpan.Zero) : null);
	}
}
