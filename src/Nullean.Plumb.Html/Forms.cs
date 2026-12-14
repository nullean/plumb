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
		if (path.Length == 0 || !path.All(c => char.IsLetterOrDigit(c) || c == '_'))
			throw Refused(lambdaText);
		return path;
	}

	private static ArgumentException Refused(string? lambdaText) =>
		new($"A form field is a property of the form's value, for example n => n.Title; got '{lambdaText}'.", nameof(lambdaText));
}

/// <summary>The inside of a <c>&lt;form&gt;</c>: fields made from the properties they edit. Disposing it writes the closing tag.</summary>
public sealed class FormScope<T>(Form<T> form, Action close) : IDisposable where T : class
{
	private readonly HashSet<string> _placed = [];

	// the lambda is never called: its text names the property (CallerArgumentExpression), and its type makes a rename a compile error
#pragma warning disable IDE0060
	public IHtmlContent Input<TValue>(Func<T, TValue> select, string? label = null, [CallerArgumentExpression(nameof(select))] string? expression = null) =>
		Field(expression, label, null);

	public IHtmlContent TextArea<TValue>(Func<T, TValue> select, string? label = null, [CallerArgumentExpression(nameof(select))] string? expression = null) =>
		Field(expression, label, InputKind.TextArea);

	public IHtmlContent Select<TValue>(Func<T, TValue> select, string? label = null, [CallerArgumentExpression(nameof(select))] string? expression = null) =>
		Field(expression, label, InputKind.Select);

	public IHtmlContent Checkbox<TValue>(Func<T, TValue> select, string? label = null, [CallerArgumentExpression(nameof(select))] string? expression = null) =>
		Field(expression, label, InputKind.Checkbox);
#pragma warning restore IDE0060

	/// <summary>Every field the type has, for a form that lists none itself.</summary>
	public IHtmlContent Fields()
	{
		var all = new HtmlContentBuilder();
		foreach (var field in form.Fields)
			all.AppendHtml(Render(field, field.Label, field.Kind));
		return all;
	}

	/// <summary>The messages no field claimed: rules about the whole value. Call it after the fields, or it claims them all.</summary>
	public IHtmlContent Errors() => Markup.Messages(form.Errors.Where(e => !_placed.Contains(e.Key)).SelectMany(e => e.Value));

	public IHtmlContent Submit(string text, string css = "btn") => Markup.Submit(text, css);

	public void Dispose() => close();

	private IHtmlContent Field(string? expression, string? label, InputKind? kind)
	{
		var name = MemberPath.Of(expression);
		var field = form.Fields.FirstOrDefault(f => f.Name == name) ?? throw new ArgumentException($"'{name}' is not a property a form can edit.");
		return Render(field, label ?? field.Label, kind ?? field.Kind);
	}

	private IHtmlContent Render(FieldInfo<T> field, string label, InputKind kind)
	{
		_ = _placed.Add(field.Name);
		return Markup.Field(field.Name, label, kind, field.Required, field.Value(form.Value), field.Options, form.Errors.GetValueOrDefault(field.Name));
	}
}
