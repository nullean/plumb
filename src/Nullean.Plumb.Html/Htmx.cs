namespace Nullean.Plumb.Html;

/// <summary>What <c>EnhanceWithHtmx()</c> turns on.</summary>
public sealed class HtmxOptions;

// what the markup of one form needs to enhance itself
internal sealed record FormEnhancement(string Action)
{
	public string FormId { get; } = "plumb-form-" + string.Concat(Action.Trim('/').Select(c => char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-'));

	// a button that changes which rows there are: the form is posted as it would be, and only the form is replaced
	public (string, string?)[] Rows => [("hx-post", Action), ("hx-target", "closest form"), ("hx-select", "#" + FormId), ("hx-swap", "outerHTML")];
}
