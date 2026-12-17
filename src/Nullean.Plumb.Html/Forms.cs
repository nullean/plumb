using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Html;

namespace Nullean.Plumb.Html;

/// <summary>A form over a value: what to show, what was wrong with it, and where it posts.</summary>
public sealed record Form<T>(
	T Value,
	IReadOnlyDictionary<string, string[]> Errors,
	FormTarget Target,
	IReadOnlyList<FieldInfo<T>> Fields,
	CsrfToken Csrf
) where T : class
{
	public bool IsNew => Target.IsNew;
	public string Action => Target.Action;
	public string Cancel => Target.Cancel;

	/// <summary>The row keys a collection was posted with, so its rows keep their identity when the form is shown again.</summary>
	public IReadOnlyDictionary<string, IReadOnlyList<string>> Rows { get; init; } = new Dictionary<string, IReadOnlyList<string>>();
}

/// <summary>Turns the text of a lambda, <c>n =&gt; n.Title</c>, into the member it selects.</summary>
public static class MemberPath
{
	public static string Of(string? lambdaText)
	{
		var arrow = lambdaText?.IndexOf("=>", StringComparison.Ordinal) ?? -1;
		if (arrow < 0)
			throw Refused(lambdaText);
		var parameter = lambdaText![..arrow].Trim().Trim('(', ')').Trim();
		var body = lambdaText[(arrow + 2)..].Trim();
		if (parameter.Length == 0 || !body.StartsWith(parameter + ".", StringComparison.Ordinal))
			throw Refused(lambdaText);
		var path = body[(parameter.Length + 1)..].Replace("?.", ".").Replace("!", "");
		if (path.Split('.').Any(part => part.Length == 0 || !part.All(c => char.IsLetterOrDigit(c) || c == '_')))
			throw Refused(lambdaText);
		return path;
	}

	private static ArgumentException Refused(string? lambdaText) =>
		new($"A form field is a property of the form's value, for example n => n.Title; got '{lambdaText}'.", nameof(lambdaText));
}

/// <summary>The inside of a <c>&lt;form&gt;</c>: fields made from the properties they edit. Disposing it writes the closing tag.</summary>
public class FormScope<T> : IDisposable where T : class
{
	private readonly Action _close;
	private readonly Action<IHtmlContent> _write;
	private readonly T _value;
	private readonly IReadOnlyList<FieldInfo<T>> _fields;
	private readonly string _name;
	private readonly string _path;
	private protected readonly FormContext Context;

	internal FormScope(Form<T> form, Action<IHtmlContent> write, Action close, FormEnhancement? htmx = null) : this(
			form.Value,
			form.Fields,
			"",
			"",
			new FormContext(form.IsNew, new Rendering(form.Errors, form.Rows, []) { Existing = !form.IsNew, Htmx = htmx }),
			write,
			close
		)
	{ }

	private protected FormScope(
		T value,
		IReadOnlyList<FieldInfo<T>> fields,
		string name,
		string path,
		FormContext context,
		Action<IHtmlContent> write,
		Action close
	) => (_value, _fields, _name, _path, Context, _write, _close) = (value, fields, name, path, context, write, close);

	// the lambda is never called: its text names the property (CallerArgumentExpression), and its type makes a rename a compile error
#pragma warning disable IDE0060
	public IHtmlContent Input<TValue>(
		Func<T, TValue> select,
		string? label = null,
		Attributes? attributes = null,
		[CallerArgumentExpression(nameof(select))] string? expression = null
	) => Field(expression, label, null, attributes);

	public IHtmlContent TextArea<TValue>(
		Func<T, TValue> select,
		string? label = null,
		Attributes? attributes = null,
		[CallerArgumentExpression(nameof(select))] string? expression = null
	) => Field(expression, label, InputKind.TextArea, attributes);

	public IHtmlContent Select<TValue>(
		Func<T, TValue> select,
		string? label = null,
		Attributes? attributes = null,
		[CallerArgumentExpression(nameof(select))] string? expression = null
	) => Field(expression, label, InputKind.Select, attributes);

	public IHtmlContent Checkbox<TValue>(
		Func<T, TValue> select,
		string? label = null,
		Attributes? attributes = null,
		[CallerArgumentExpression(nameof(select))] string? expression = null
	) => Field(expression, label, InputKind.Checkbox, attributes);

	/// <summary>
	/// The rows of a collection, to lay out yourself: <c>@foreach (var row in f.Rows(n =&gt; n.Lines)) { @row.Input(l =&gt; l.Sku) @row.Remove() }</c>,
	/// then <c>@f.AddRow(n =&gt; n.Lines)</c>.
	/// </summary>
	public IEnumerable<RowScope<TItem>> Rows<TItem>(
		Func<T, IEnumerable<TItem>?> select,
		[CallerArgumentExpression(nameof(select))] string? expression = null
	) where TItem : class
	{
		var (list, name, path) = List<TItem>(expression);
		if (list.Scalar)
			throw new ArgumentException($"'{name}' is a list of values: f.Input(n => n.{name}) writes it whole.");
		_ = Context.Rendering.Placed.Add(path);
		var items = list.Items(_value);
		var keys = Context.Rendering.Keys(name, items.Length);
		_write(Markup.RowIndex(name, ""));
		for (var i = 0; i < items.Length; i++)
		{
			_write(Markup.RowIndex(name, keys[i]));
			var row = $"{path}[{i}]";
			yield return new RowScope<TItem>(items[i], list.Fields, name, keys[i], row, Context, _write);
		}
	}

	/// <summary>
	/// The rows of a collection of different types: <c>@foreach (var row in f.Variants(d =&gt; d.Shapes)) { if (row.As&lt;Circle&gt;() is { } circle)
	/// { @circle.Input(c =&gt; c.Radius) } @row.TypeSelect() @row.Remove() }</c>, then <c>@f.AddRow(d =&gt; d.Shapes)</c>.
	/// </summary>
	public IEnumerable<VariantScope<TItem>> Variants<TItem>(
		Func<T, IEnumerable<TItem>?> select,
		[CallerArgumentExpression(nameof(select))] string? expression = null
	)
	{
		var (list, name, path) = VariantList<TItem>(expression);
		_ = Context.Rendering.Placed.Add(path);
		var items = list.Items(_value);
		var keys = Context.Rendering.Keys(name, items.Length);
		_write(Markup.RowIndex(name, ""));
		for (var i = 0; i < items.Length; i++)
		{
			_write(Markup.RowIndex(name, keys[i]));
			var variant = list.Of(items[i]);
			if (variant is not null)
				_write(Markup.RowKind($"{name}[{keys[i]}]", variant.Key));
			yield return new VariantScope<TItem>(items[i], list.Variants, variant, name, keys[i], $"{path}[{i}]", Context, _write);
		}
	}

	/// <summary>The button that adds a row of one type to such a collection; <see cref="AddRow{TItem}"/> writes one for each.</summary>
	public IHtmlContent AddVariant<TItem>(
		Func<T, IEnumerable<TItem>?> select,
		string type,
		string? text = null,
		Attributes? attributes = null,
		[CallerArgumentExpression(nameof(select))] string? expression = null
	)
	{
		var (list, name, _) = VariantList<TItem>(expression);
		var variant = list.Variants.FirstOrDefault(v => v.Key == type) ?? throw new ArgumentException($"'{type}' is not a type of '{name}'.");
		return Markup.AddVariant(name, variant.Key, text ?? $"Add {variant.Label.ToLowerInvariant()}", Context.Rendering.Htmx, attributes);
	}

	/// <summary>The button that adds a row to a collection written with <see cref="Rows{TItem}"/>.</summary>
	public IHtmlContent AddRow<TItem>(
		Func<T, IEnumerable<TItem>?> select,
		string? text = null,
		Attributes? attributes = null,
		[CallerArgumentExpression(nameof(select))] string? expression = null
	)
	{
		var member = MemberPath.Of(expression);
		if (_fields.FirstOrDefault(f => f.Name == member)?.Nested is VariantField<T, TItem> variants)
		{
			var all = new HtmlContentBuilder();
			foreach (var variant in variants.Variants)
				_ = all.AppendHtml(
					Markup.AddVariant(_name + member, variant.Key, $"Add {variant.Label.ToLowerInvariant()}", Context.Rendering.Htmx, attributes)
				);
			return all;
		}
		var (_, name, _) = List<TItem>(expression);
		return Markup.AddRow(name, text ?? Markup.Humanize(name), Context.Rendering.Htmx, attributes);
	}
#pragma warning restore IDE0060

	/// <summary>Every field the type has, for a form that lists none itself.</summary>
	public IHtmlContent Fields()
	{
		var all = new HtmlContentBuilder();
		string? open = null;
		foreach (var field in _fields)
		{
			// neighbours that name the same group share a fieldset
			if (field.Group != open)
			{
				if (open is not null)
					_ = all.AppendHtml("</fieldset>");
				if (field.Group is { Length: > 0 } group)
					_ = all.AppendHtml($"<fieldset class=\"group\"><legend>{Markup.Encode(group)}</legend>");
				open = field.Group is { Length: > 0 } ? field.Group : null;
			}
			_ = all.AppendHtml(FieldRendering.Render(field, _value, _name, _path, Context.Rendering, null, null));
		}
		if (open is not null)
			_ = all.AppendHtml("</fieldset>");
		return all;
	}

	/// <summary>The messages no field claimed: rules about the whole value. Call it after the fields, or it claims them all.</summary>
	public IHtmlContent Errors()
	{
		var unplaced = Context.Rendering.Errors.Where(e => !Context.Rendering.Placed.Contains(e.Key)).SelectMany(e => e.Value);
		return Context.Rendering.Htmx is { } htmx ? Markup.Group(htmx.ErrorsId, unplaced) : Markup.Messages(unplaced);
	}

	public IHtmlContent Submit(string text, string css = "btn", Attributes? attributes = null) => Markup.Submit(text, css, attributes);

	public void Dispose()
	{
		_close();
		GC.SuppressFinalize(this);
	}

	private IHtmlContent Field(string? expression, string? label, InputKind? kind, Attributes? attributes) =>
		FieldRendering.Find(_fields, _value, _name, _path, MemberPath.Of(expression), label, kind, Context.Rendering, attributes);

	private (VariantField<T, TItem> List, string Name, string Path) VariantList<TItem>(string? expression)
	{
		var member = MemberPath.Of(expression);
		return _fields.FirstOrDefault(f => f.Name == member)?.Nested is VariantField<T, TItem> list
			? (list, _name + member, _path + member)
			: throw new ArgumentException($"'{member}' is not a collection of different types a form can edit.");
	}

	private (ListField<T, TItem> List, string Name, string Path) List<TItem>(string? expression)
	{
		var member = MemberPath.Of(expression);
		return _fields.FirstOrDefault(f => f.Name == member)?.Nested is ListField<T, TItem> list
			? (list, _name + member, _path + member)
			: throw new ArgumentException($"'{member}' is not a collection a form can edit.");
	}
}

// what a form and its rows share
internal sealed record FormContext(bool IsNew, Rendering Rendering)
{
	public FormContext InARow() => this with { Rendering = Rendering with { MayBeBlank = true } };
}

/// <summary>One row of a collection: the same field helpers, over the item.</summary>
public sealed class RowScope<TItem> : FormScope<TItem> where TItem : class
{
	private readonly string _list;
	private readonly string _key;

	internal RowScope(
		TItem item,
		IReadOnlyList<FieldInfo<TItem>> fields,
		string list,
		string key,
		string path,
		FormContext context,
		Action<IHtmlContent> write
	) : base(item, fields, $"{list}[{key}].", path + ".", context.InARow(), write, static () =>
		{ }) => (_list, _key) = (list, key);

	/// <summary>The button that removes this row.</summary>
	public IHtmlContent Remove(string text = "Remove", Attributes? attributes = null) =>
		Markup.RemoveRow(_list, _key, Context.Rendering.Htmx, text, attributes);
}

/// <summary>One row of a collection of different types. <see cref="As{TCase}"/> gives the field helpers of the type it is.</summary>
public sealed class VariantScope<TItem>
{
	private readonly Variant<TItem>? _variant;
	private readonly IReadOnlyList<Variant<TItem>> _variants;
	private readonly string _list;
	private readonly string _key;
	private readonly string _path;
	private readonly FormContext _context;
	private readonly Action<IHtmlContent> _write;

	internal VariantScope(
		TItem item,
		IReadOnlyList<Variant<TItem>> variants,
		Variant<TItem>? variant,
		string list,
		string key,
		string path,
		FormContext context,
		Action<IHtmlContent> write
	) => (Item, _variants, _variant, _list, _key, _path, _context, _write) = (item, variants, variant, list, key, path, context, write);

	public TItem Item { get; }

	/// <summary>The row's type, as the form posts it: the discriminator, or the case's name.</summary>
	public string? Type => _variant?.Key;

	/// <summary>The field helpers for this row when it is a <typeparamref name="TCase"/>; null when it is something else.</summary>
	public RowScope<TCase>? As<TCase>() where TCase : class =>
		_variant is Variant<TItem, TCase> variant && variant.Narrow(Item) is { } value
			? new RowScope<TCase>(value, variant.Fields, _list, _key, _path, _context, _write)
			: null;

	/// <summary>The choice of type, with the button that applies it.</summary>
	public IHtmlContent TypeSelect() =>
		_variant is null
			? HtmlString.Empty
			: new HtmlContentBuilder().AppendHtml(Markup.TypeSelect($"{_list}[{_key}]", _variants.Select(v => (v.Key, v.Label)), _variant.Key)).AppendHtml(
				Markup.ChangeType(_list, _key, _context.Rendering.Htmx)
			);

	/// <summary>The button that removes this row.</summary>
	public IHtmlContent Remove(string text = "Remove", Attributes? attributes = null) =>
		Markup.RemoveRow(_list, _key, _context.Rendering.Htmx, text, attributes);
}
