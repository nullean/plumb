namespace Nullean.Plumb.Html;

/// <summary>What <c>EnhanceWithHtmx()</c> turns on.</summary>
public sealed class HtmxOptions
{
	/// <summary>A list's next page is fetched when its link scrolls into view, and not only when it is pressed.</summary>
	public bool InfiniteScroll { get; set; }
}

// what the markup of one form needs to enhance itself
internal sealed record FormEnhancement(string Action)
{
	public string FormId { get; } = "plumb-form-" + string.Concat(Action.Trim('/').Select(c => char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-'));

	// the form's own messages, the ones no input claimed
	public string ErrorsId => FormId + "-errors";

	// an input asks about the whole form when it changes, and is answered with messages only
	public (string, string?)[] Check(string name) => [("hx-post", $"{Action}/_validate?field={Uri.EscapeDataString(name)}"), ("hx-swap", "none")];

	// a button that changes which rows there are: the form is posted as it would be, and only the form is replaced
	public (string, string?)[] Rows => [("hx-post", Action), ("hx-target", "closest form"), ("hx-select", "#" + FormId), ("hx-swap", "outerHTML")];
}
