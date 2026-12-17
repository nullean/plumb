using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Html;

// `Accept: text/csv` (or `/notes.csv`) for a list, from the same field information as the HTML pages: a header row of the labels and a row
// for each item (RFC 4180, CRLF). A spreadsheet runs a cell that starts with = + - @ as a formula, so such a cell is written with a leading
// quote: what a person's own text says is never code. Reading only; anything else is answered as JSON would answer it.
internal sealed class CsvRepresentation(HtmlViews views, IServiceProvider services) : IRepresentation
{
	public string Type => "text";
	public string Subtype => "csv";
	public int Preference => 25;
	public bool HandlesForms => false;

	public bool CanRead(HttpRequest request) => false;

	public ValueTask<Bound<T>> ReadAsync<T>(HttpContext context, T? current) where T : class =>
		new(new Bound<T>(null, Problems.Of(StatusCodes.Status415UnsupportedMediaType, "CSV is for reading; send JSON or a form."), []));

	public async Task WriteAsync<T>(HttpContext context, Reply<T> reply) where T : class
	{
		if (views.Find<T>() is not { } view || reply is not (Reply<T>.Listed or Reply<T>.Streamed or Reply<T>.Shown))
		{
			await Fallback(context, reply).ConfigureAwait(false);
			return;
		}
		var fields = view.Fields.Where(f => f.Nested is null && f.Kind != InputKind.Password).ToArray();
		var response = context.Response;
		response.ContentType = "text/csv; charset=utf-8";
		response.Headers.ContentDisposition = $"attachment; filename=\"{Name(view.Title)}.csv\"";
		await response.WriteAsync(Row(fields.Select(f => f.Label)), context.RequestAborted).ConfigureAwait(false);
		switch (reply)
		{
			case Reply<T>.Listed listed:
				foreach (var item in listed.Items)
					await response.WriteAsync(Row(fields.Select(f => FieldRendering.Display(f, item))), context.RequestAborted).ConfigureAwait(false);
				break;
			case Reply<T>.Streamed streamed:
				await foreach (var item in streamed.Items.WithCancellation(context.RequestAborted).ConfigureAwait(false))
					await response.WriteAsync(Row(fields.Select(f => FieldRendering.Display(f, item))), context.RequestAborted).ConfigureAwait(false);
				break;
			case Reply<T>.Shown shown:
				await response.WriteAsync(Row(fields.Select(f => FieldRendering.Display(f, shown.Item))), context.RequestAborted).ConfigureAwait(false);
				break;
		}
	}

	private Task Fallback<T>(HttpContext context, Reply<T> reply) where T : class =>
		services.GetServices<IRepresentation>().FirstOrDefault(r => r.Subtype == "json") is { } json
			? json.WriteAsync(context, reply)
			: Problems.WriteAsync(context, Problems.Of(StatusCodes.Status406NotAcceptable, "There is no CSV for this.", "Ask for application/json."));

	private static string Name(string title) => new([.. title.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')]);

	internal static string Row(IEnumerable<string?> cells) => string.Join(',', cells.Select(Cell)) + "\r\n";

	internal static string Cell(string? value)
	{
		if (string.IsNullOrEmpty(value))
			return "";
		if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
			value = "'" + value;
		return value.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
	}
}
