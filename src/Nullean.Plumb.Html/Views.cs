using System.ComponentModel;
using Microsoft.AspNetCore.Http;
using RazorSlices;

namespace Nullean.Plumb.Html;

public enum InputKind
{
	Text,
	TextArea,
	Number,
	Checkbox,
	Date,
	DateTime,
	Time,
	Select,
	Email,
	Url,
	Group,
	List,
	Password,
	Range,
	Radio,
	CheckboxGroup,
	File
}

/// <summary>One property a form can edit. The generator describes each from the property and its DataAnnotations.</summary>
public sealed record FieldInfo<T>(string Name, string Label, InputKind Kind, bool Required, Func<T, string?> Value, IReadOnlyList<string>? Options = null)
{
	/// <summary>Set for a record or a collection, which is made of fields of its own.</summary>
	public NestedField<T>? Nested { get; init; }

	/// <summary>For a file: the key of the one the value has, which is what a page links to.</summary>
	public Func<T, string?>? Key { get; init; }

	/// <summary>What a browser checks before it posts.</summary>
	public FieldRules? Rules { get; init; }

	/// <summary>The options a <see cref="InputKind.CheckboxGroup"/> has checked.</summary>
	public Func<T, IReadOnlyList<string>>? Chosen { get; init; }

	/// <summary>Help text, from <c>[Display(Description = ...)]</c>: written under the input and tied to it with <c>aria-describedby</c>.</summary>
	public string? Help { get; init; }

	/// <summary>A hint inside an empty input, from <c>[Display(Prompt = ...)]</c>.</summary>
	public string? Prompt { get; init; }

	/// <summary>The fieldset the field is in, from <c>[Display(GroupName = ...)]</c>: neighbours with the same name share one.</summary>
	public string? Group { get; init; }

	/// <summary>What the generator calls to add what <c>[Display]</c> says.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	public FieldInfo<T> Described(string? help, string? prompt, string? group) => this with { Help = help, Prompt = prompt, Group = group };
}

/// <summary>What an input asks of the browser, from the property's DataAnnotations. The server checks what is posted all the same.</summary>
public sealed record FieldRules(
	int? MinLength = null,
	int? MaxLength = null,
	string? Min = null,
	string? Max = null,
	string? Pattern = null,
	bool Whole = false,
	bool AllowsEmpty = false
);

/// <summary>A posted form applied onto a value, with what could not be parsed.</summary>
public sealed record FormRead<T>(T Value, IReadOnlyList<Violation> Errors)
{
	/// <summary>The row keys of each posted collection, in order.</summary>
	public IReadOnlyDictionary<string, IReadOnlyList<string>> Rows { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

	/// <summary>A row was added or removed: show the form again, save nothing.</summary>
	public bool Redisplay { get; init; }
}

/// <summary>Everything HTML needs to know about one type. The generator builds these in the host; a page left null is the default one.</summary>
public sealed record EntityView<T>(string Title, Func<T> Empty, IReadOnlyList<FieldInfo<T>> Fields, Func<T, IFormCollection, FormRead<T>> Read) where T : class
{
	/// <summary>The id as a route segment; null for a type that is only a form (an action's input).</summary>
	public Func<T, string>? Id { get; init; }

	public Func<ListModel<T>, HttpContext, ValueTask<PageView>>? ListPage { get; init; }
	public Func<ShowModel<T>, HttpContext, ValueTask<PageView>>? ShowPage { get; init; }
	public Func<FormModel<T>, HttpContext, ValueTask<PageView>>? FormPage { get; init; }
}

/// <summary>Filled by the generated <c>AddHtml()</c>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class HtmlViews
{
	private readonly Dictionary<Type, object> _views = [];
	private readonly Dictionary<Type, Func<Page, HttpContext, ValueTask<RazorSlice>>> _layouts = [];

	/// <summary>Wraps a page in the app's layout; the generator points this at <c>Common/Layout.cshtml</c> when there is one.</summary>
	public Func<Page, HttpContext, ValueTask<RazorSlice>>? Layout { get; set; }

	/// <summary>
	/// The page a browser gets for a 403, 404 or 500 that would have no body; the generator points this at <c>Common/ErrorPage.cshtml</c>
	/// when there is one. Without it the page says the status in a few words.
	/// </summary>
	public Func<ErrorModel, HttpContext, ValueTask<PageView>>? ErrorPage { get; set; }

	/// <summary>A module's own layout, instead of <see cref="Layout"/>: the generator adds one for <c>{Module}/Layout.cshtml</c>.</summary>
	public void AddLayout(Type module, Func<Page, HttpContext, ValueTask<RazorSlice>> layout) => _layouts[module] = layout;

	internal Func<Page, HttpContext, ValueTask<RazorSlice>>? LayoutOf(Type? module) =>
		module is not null ? _layouts.GetValueOrDefault(module) ?? Layout : Layout;

	// what a library's registration calls: its page, where the app and the libraries before it have none
	public void TryAddListPage<T>(Func<ListModel<T>, HttpContext, ValueTask<PageView>> page) where T : class
	{
		if (Find<T>() is { ListPage: null } view)
			Add(view with { ListPage = page });
	}

	public void TryAddShowPage<T>(Func<ShowModel<T>, HttpContext, ValueTask<PageView>> page) where T : class
	{
		if (Find<T>() is { ShowPage: null } view)
			Add(view with { ShowPage = page });
	}

	public void TryAddFormPage<T>(Func<FormModel<T>, HttpContext, ValueTask<PageView>> page) where T : class
	{
		if (Find<T>() is { FormPage: null } view)
			Add(view with { FormPage = page });
	}

	public void TryAddLayout(Type module, Func<Page, HttpContext, ValueTask<RazorSlice>> layout) => _layouts.TryAdd(module, layout);

	public void Add<T>(EntityView<T> view) where T : class => _views[typeof(T)] = view;

	public EntityView<T>? Find<T>() where T : class => _views.GetValueOrDefault(typeof(T)) as EntityView<T>;
}
