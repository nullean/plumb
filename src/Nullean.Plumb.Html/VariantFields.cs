using System.ComponentModel;
using Microsoft.AspNetCore.Html;

namespace Nullean.Plumb.Html;

/// <summary>One of the types a row can be: a derived record, or a case of a union. The generator builds these.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class Variant<TItem>
{
	private protected Variant(string key, string label) => (Key, Label) = (key, label);

	/// <summary>What the form posts to say which type a row is.</summary>
	public string Key { get; }

	public string Label { get; }

	internal abstract bool HasFields { get; }

	internal abstract bool Is(TItem item);

	// onto the stored value when it is of this type, otherwise onto an empty one
	internal abstract TItem Read(FormReader reader, TItem? current);

	internal abstract IHtmlContent Render(TItem item, string namePrefix, string pathPrefix, Rendering context);

	internal abstract string Display(TItem item);
}

/// <inheritdoc cref="Variant{TItem}"/>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class Variant<TItem, TCase>(
	string key,
	string label,
	Func<TItem, TCase?> narrow,
	Func<TCase, TItem> widen,
	Func<TCase> empty,
	IReadOnlyList<FieldInfo<TCase>> fields,
	Func<FormReader, TCase, TCase> read
) : Variant<TItem>(key, label) where TCase : class
{
	internal IReadOnlyList<FieldInfo<TCase>> Fields => fields;

	internal TCase? Narrow(TItem item) => narrow(item);

	internal override bool HasFields => fields.Count > 0;

	internal override bool Is(TItem item) => narrow(item) is not null;

	internal override TItem Read(FormReader reader, TItem? current) => widen(read(reader, (current is null ? null : narrow(current)) ?? empty()));

	internal override IHtmlContent Render(TItem item, string namePrefix, string pathPrefix, Rendering context)
	{
		var value = narrow(item) ?? empty();
		var all = new HtmlContentBuilder();
		foreach (var field in fields)
			_ = all.AppendHtml(FieldRendering.Render(field, value, namePrefix, pathPrefix, context, null, null));
		return all;
	}

	internal override string Display(TItem item)
	{
		var value = narrow(item) ?? empty();
		var text = string.Join(", ", fields.Select(f => FieldRendering.Display(f, value)).Where(t => !string.IsNullOrEmpty(t)));
		return text.Length == 0 ? Label : $"{Label}: {text}";
	}
}

/// <summary>A collection whose rows are of different types: each says which, and there is a button to add one of each.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class VariantField<T, TItem>(Func<T, IEnumerable<TItem>?> get, IReadOnlyList<Variant<TItem>> variants) : NestedField<T>
{
	internal IReadOnlyList<Variant<TItem>> Variants => variants;

	internal TItem[] Items(T owner) => get(owner)?.ToArray() ?? [];

	// null for a value of a type no variant describes: it is shown as a row that can only be removed
	internal Variant<TItem>? Of(TItem item) => variants.FirstOrDefault(v => v.Is(item));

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
			_ = group.AppendHtml("<div class=\"row\">").AppendHtml(Markup.RowIndex(name, keys[i]));
			if (Of(items[i]) is { } variant)
			{
				_ = group
					.AppendHtml(Markup.RowKind(rowName, variant.Key))
					.AppendHtml(Markup.TypeSelect(rowName, variants.Select(v => (v.Key, v.Label)), variant.Key))
					.AppendHtml(Markup.ChangeType(name, keys[i], context.Htmx))
					.AppendHtml(variant.Render(items[i], rowName + ".", rowPath + ".", context with { MayBeBlank = true }));
			}
			_ = group
				.AppendHtml(Markup.Messages(context.Claim(rowPath) ?? [], rowName, context.Htmx))
				.AppendHtml(Markup.RemoveRow(name, keys[i], context.Htmx))
				.AppendHtml("</div>");
		}
		_ = group.AppendHtml(Markup.Messages(context.Claim(path) ?? [], name, context.Htmx));
		foreach (var variant in variants)
			_ = group.AppendHtml(Markup.AddVariant(name, variant.Key, $"Add {variant.Label.ToLowerInvariant()}", context.Htmx));
		return group.AppendHtml("</fieldset>");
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
	) => throw new ArgumentException($"'{name}' is a collection: write its rows with f.Variants(n => n.{name}).");

	internal override string? Display(T owner) => string.Join("; ", Items(owner).Select(item => Of(item)?.Display(item) ?? item?.ToString()));
}
