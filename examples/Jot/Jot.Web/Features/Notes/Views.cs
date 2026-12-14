using Jot.Domain;
using Jot.Services;
using Jot.Web.Common;
using Nullean.Plumb.Html;

namespace Jot.Web.Features.Notes;

/// <summary>What the notes' own layout needs on top of the chrome's.</summary>
public sealed record SectionModel(string Title, IReadOnlyList<NavItem> Nav, int Count) : ChromeModel(Title, Nav);

/// <summary>Every page of this app that has no composer of its own is given one of these.</summary>
public sealed record AppView<TModel>(TModel Page, SectionModel Layout);

public sealed class AppComposer<TModel>(Chrome chrome, NoteService notes) : IViewComposer<TModel, AppView<TModel>>
{
	public ValueTask<AppView<TModel>> Compose(TModel model, HttpContext context)
	{
		var page = chrome.For(context, "Notes");
		return new(new AppView<TModel>(model, new SectionModel(page.Title, page.Nav, notes.All().Count)));
	}
}

public sealed record NoteShow(ShowModel<Note> Page, SectionModel Layout);

/// <summary>A note's page is titled after the note.</summary>
public sealed class NoteShowComposer(Chrome chrome, NoteService notes) : IViewComposer<ShowModel<Note>, NoteShow>
{
	public ValueTask<NoteShow> Compose(ShowModel<Note> model, HttpContext context)
	{
		var page = chrome.For(context, model.Item.Title);
		return new(new NoteShow(model, new SectionModel(page.Title, page.Nav, notes.All().Count)));
	}
}
