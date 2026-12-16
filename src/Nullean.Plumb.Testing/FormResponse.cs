using System.Net;
using System.Text.RegularExpressions;

namespace Nullean.Plumb.Testing;

/// <summary>The answer to a form post, with the messages a rejected form put beside its fields.</summary>
public sealed partial class FormResponse
{
	private FormResponse(HttpStatusCode status, string html, Uri? location, IReadOnlyDictionary<string, string[]> errors, HttpResponseMessage response)
	{
		Status = status;
		Html = html;
		Location = location;
		Errors = errors;
		Response = response;
	}

	public HttpStatusCode Status { get; }

	/// <summary>The page the form answered with: a rejected form is the page again, with what was typed.</summary>
	public string Html { get; }

	/// <summary>Where a form that went through sends the browser next.</summary>
	public Uri? Location { get; }

	/// <summary>
	/// The messages by the id of the field they sit beside: <c>title</c> for <c>Title</c>, <c>lines-sku</c> for <c>Lines[0].Sku</c>. Messages that belong
	/// to no field, such as a rule about the whole record, are under the empty string.
	/// </summary>
	public IReadOnlyDictionary<string, string[]> Errors { get; }

	public HttpResponseMessage Response { get; }

	internal static async Task<FormResponse> ReadAsync(HttpResponseMessage response)
	{
		var html = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
		var errors = new Dictionary<string, List<string>>();
		foreach (Match m in Placed().Matches(html))
			Add(errors, m.Groups[1].Value, m.Groups[2].Value);
		foreach (Match m in Unplaced().Matches(html))
			Add(errors, "", m.Groups[1].Value);
		return new FormResponse(response.StatusCode, html, response.Headers.Location, errors.ToDictionary(e => e.Key, e => e.Value.ToArray()), response);
	}

	private static void Add(Dictionary<string, List<string>> errors, string field, string message)
	{
		var text = WebUtility.HtmlDecode(message);
		if (text.Length == 0)
			return;
		if (!errors.TryGetValue(field, out var list))
			errors[field] = list = [];
		list.Add(text);
	}

	/// <summary>Fails unless the form was refused with <c>422</c> and the page shows <paramref name="message"/> beside <paramref name="field"/>.</summary>
	/// <param name="field">The id of the field: <c>title</c> for <c>Title</c>. Empty for a message that belongs to no field.</param>
	/// <param name="message">The whole message. Null accepts any message for the field.</param>
	public FormResponse ShouldBeRejected(string field, string? message = null)
	{
		if (Status != HttpStatusCode.UnprocessableEntity)
			throw new PlumbTestException($"Expected the form to be refused with 422, but it answered {(int)Status}.");
		PlumbAssert.HasError(Errors, field, message);
		return this;
	}

	/// <summary>Fails unless the form went through: a <c>303</c> to the page it names.</summary>
	public FormResponse ShouldRedirect(string? to = null)
	{
		if (Status != HttpStatusCode.SeeOther)
			throw new PlumbTestException($"Expected the form to redirect with 303, but it answered {(int)Status}. {Summary()}");
		if (to is not null && Location?.OriginalString != to)
			throw new PlumbTestException($"Expected the form to redirect to {to}, but it went to {Location?.OriginalString ?? "nowhere"}.");
		return this;
	}

	private string Summary() =>
		Errors.Count == 0 ? "" : "Messages on the page: " + string.Join("; ", Errors.SelectMany(e => e.Value.Select(m => $"{e.Key}: {m}")));

	[GeneratedRegex("<span id=\"([^\"]+)-error\" class=\"field-error\" role=\"alert\">([^<]*)</span>")]
	private static partial Regex Placed();

	[GeneratedRegex("<p class=\"field-error\" role=\"alert\">([^<]*)</p>")]
	private static partial Regex Unplaced();
}
