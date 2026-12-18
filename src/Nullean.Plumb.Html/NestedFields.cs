using System.ComponentModel;
using Microsoft.AspNetCore.Html;

namespace Nullean.Plumb.Html;

// what rendering a form needs to know wherever it is in the value
internal sealed record Rendering(IReadOnlyDictionary<string, string[]> Errors, IReadOnlyDictionary<string, IReadOnlyList<string>> Rows, HashSet<string> Placed)
{
	/// <summary>Inside a row or an optional record: left blank it is nothing, so the browser does not insist on it.</summary>
	public bool MayBeBlank { get; init; }

	/// <summary>The form edits something there already is, so a blank password keeps it.</summary>
	public bool Existing { get; init; }

	/// <summary>Set when the form's buttons are to work without a reload.</summary>
	public FormEnhancement? Htmx { get; init; }

	public IReadOnlyList<string>? Claim(string path)
	{
		_ = Placed.Add(path);
		return Errors.GetValueOrDefault(path);
	}

	// the keys the form was posted with, so a row keeps its identity; positions for a value nobody has posted yet
	public IReadOnlyList<string> Keys(string name, int count) =>
		Rows.TryGetValue(name, out var keys) && keys.Count == count
			? keys
			: [.. Enumerable.Range(0, count).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture))];
}

/// <summary>A property that is itself made of fields: a record, or a collection. The generator builds these.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class NestedField<T>
{
	internal abstract IHtmlContent Render(T owner, string name, string path, string label, Rendering context);

	/// <summary>One field further down, for a page that names <c>n =&gt; n.Address.Street</c>.</summary>
	internal abstract IHtmlContent Descend(
		T owner,
		string name,
		string path,
		string rest,
		string? label,
		InputKind? kind,
		Rendering context,
		Attributes? attributes
	);

	internal abstract string? Display(T owner);
}

internal static class FieldRendering
{
	public static IHtmlContent Render<T>(
		FieldInfo<T> field,
		T owner,
		string namePrefix,
		string pathPrefix,
		Rendering context,
		string? label,
		InputKind? kind,
		Attributes? attributes = null
	)
	{
		var name = namePrefix + field.Name;
		var path = pathPrefix + field.Name;
		var picks = Pickers.Of(typeof(T), field.Name);
		var search = Pickers.SearchUrl(typeof(T), field.Name);
		return field.Nested is { } nested
			? nested.Render(owner, name, path, Texts.T(label ?? field.Label), context)
			: Markup.Field(
				name,
				Texts.T(label ?? field.Label),
				picks is null ? kind ?? field.Kind : InputKind.Select,
				field.Required,
				field.Value(owner),
				field.Options,
				context.Claim(path),
				field.Rules,
				field.Chosen?.Invoke(owner),
				context.MayBeBlank || (field.Kind == InputKind.Password && context.Existing),
				attributes,
				context.Htmx,
				field.Help,
				field.Prompt,
				picks,
				search
			);
	}

	public static IHtmlContent Find<T>(
		IReadOnlyList<FieldInfo<T>> fields,
		T owner,
		string namePrefix,
		string pathPrefix,
		string member,
		string? label,
		InputKind? kind,
		Rendering context,
		Attributes? attributes = null
	)
	{
		var dot = member.IndexOf('.', StringComparison.Ordinal);
		var first = dot < 0 ? member : member[..dot];
		var field = fields.FirstOrDefault(f => f.Name == first) ?? throw new ArgumentException($"'{first}' is not a property a form can edit.");
		if (dot < 0)
			return attributes is null || field.Nested is null
				? Render(field, owner, namePrefix, pathPrefix, context, label, kind, attributes)
				: throw new ArgumentException($"Attributes go on one input, and '{first}' is several.");
		var nested = field.Nested ?? throw new ArgumentException($"'{first}' has no fields of its own.");
		return nested.Descend(owner, namePrefix + first, pathPrefix + first, member[(dot + 1)..], label, kind, context, attributes);
	}

	/// <summary>Where the value of a picker's property is, when its choice says.</summary>
	public static string? Link<T>(FieldInfo<T> field, T owner) =>
		field.Kind == InputKind.File
			? field.Key?.Invoke(owner) is { Length: > 0 } key && FileLinks.Root is { } root ? $"{root}/{Uri.EscapeDataString(key)}" : null
			: field.Nested is null ? Pickers.Url(typeof(T), field.Name, field.Value(owner)) : null;

	public static string? Display<T>(FieldInfo<T> field, T owner) =>
		field.Nested is { } nested ? nested.Display(owner) : Pickers.Label(typeof(T), field.Name, field.Value(owner));
}

/// <summary>A record inside the value: its own fields, in a group.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ObjectField<T, TChild>(
	Func<T, TChild?> get,
	Func<TChild> empty,
	IReadOnlyList<FieldInfo<TChild>> fields,
	bool optional = false
) : NestedField<T> where TChild : class
{
	private Rendering Inside(Rendering context) => optional ? context with { MayBeBlank = true } : context;

	internal override IHtmlContent Render(T owner, string name, string path, string label, Rendering context)
	{
		var value = get(owner) ?? empty();
		var group = new HtmlContentBuilder().AppendHtml($"<fieldset id=\"{Markup.Id(name)}\"><legend>{Markup.Encode(label)}</legend>");
		foreach (var field in fields)
			_ = group.AppendHtml(FieldRendering.Render(field, value, name + ".", path + ".", Inside(context), null, null));
		return group.AppendHtml(Markup.Messages(context.Claim(path) ?? [], name, context.Htmx)).AppendHtml("</fieldset>");
	}

	internal override IHtmlContent Descend(
		T owner,
		string name,
		string path,
		string rest,
		string? label,
		InputKind? kind,
		Rendering context,
		Attributes? attributes
	) => FieldRendering.Find(fields, get(owner) ?? empty(), name + ".", path + ".", rest, label, kind, Inside(context), attributes);

	internal override string? Display(T owner) =>
		get(owner) is { } value ? string.Join(", ", fields.Select(f => FieldRendering.Display(f, value)).Where(text => !string.IsNullOrEmpty(text))) : null;
}

/// <summary>A collection: a row per item, with buttons that add and remove rows.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ListField<T, TItem>(Func<T, IEnumerable<TItem>?> get, IReadOnlyList<FieldInfo<TItem>> fields, bool scalar) : NestedField<T>
{
	internal IReadOnlyList<FieldInfo<TItem>> Fields => fields;

	internal bool Scalar => scalar;

	internal TItem[] Items(T owner) => get(owner)?.ToArray() ?? [];

	internal override IHtmlContent Render(T owner, string name, string path, string label, Rendering context)
	{
		var items = Items(owner);
		var keys = context.Keys(name, items.Length);
		var group = new HtmlContentBuilder().AppendHtml($"<fieldset id=\"{Markup.Id(name)}\"><legend>{Markup.Encode(label)}</legend>").AppendHtml(
			Markup.RowIndex(name, "")
		);
		for (var i = 0; i < items.Length; i++)
		{
			var (rowName, rowPath) = ($"{name}[{keys[i]}]", $"{path}[{i}]");
			var (childName, childPath) = scalar ? (rowName, rowPath) : (rowName + ".", rowPath + ".");
			_ = group.AppendHtml("<div class=\"row\">").AppendHtml(Markup.RowIndex(name, keys[i]));
			foreach (var field in fields)
				_ = group.AppendHtml(
					FieldRendering.Render(field, items[i], childName, childPath, context with { MayBeBlank = true }, scalar ? $"{label} {i + 1}" : null, null)
				);
			// a rule about the whole row; a scalar row's own input has already claimed its errors
			if (!scalar)
				_ = group.AppendHtml(Markup.Messages(context.Claim(rowPath) ?? [], rowName, context.Htmx));
			_ = group.AppendHtml(Markup.RemoveRow(name, keys[i], context.Htmx)).AppendHtml("</div>");
		}
		return group
			.AppendHtml(Markup.Messages(context.Claim(path) ?? [], name, context.Htmx))
			.AppendHtml(Markup.AddRow(name, label, context.Htmx))
			.AppendHtml("</fieldset>");
	}

	internal override IHtmlContent Descend(
		T owner,
		string name,
		string path,
		string rest,
		string? label,
		InputKind? kind,
		Rendering context,
		Attributes? attributes
	) => throw new ArgumentException($"'{name}' is a collection: write its rows with f.Rows(n => n.{name}).");

	internal override string? Display(T owner) =>
		string.Join(
			scalar ? ", " : "; ",
			Items(owner).Select(item => string.Join(", ", fields.Select(f => FieldRendering.Display(f, item)).Where(text => !string.IsNullOrEmpty(text))))
		);
}
