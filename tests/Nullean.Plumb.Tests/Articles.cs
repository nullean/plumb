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

	public Article? Find(int id) => id == 1 ? Current : null;
}

public sealed class ArticlesModule : Module<Article, int, ArticleStore>
{
	protected override void Configure(ModuleBuilder<Article, int, ArticleStore> f) => f.Show.Use((s, id) => s.Find(id));
}
