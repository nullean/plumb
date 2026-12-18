using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;

namespace Nullean.Plumb;

/// <summary>
/// <c>POST /{route}/import</c>: many rows in one request, as <c>text/csv</c> (the first line names the columns) or <c>application/x-ndjson</c> (one JSON object a line). Each row is read as
/// the entity is, checked by its rules, and made by the module's own <c>Create</c> call, so the service runs for each. By default nothing is made unless every row is valid, and the
/// answer names each row that is not (<see cref="AcceptValid"/> makes the valid rows and reports the rest). There is no transaction: a <c>Create</c> that fails after others
/// have been made leaves them made, which the answer says. Needs <c>Create</c>; who may import is what <c>Endpoint(...)</c> says, since there is no item to ask a policy about.
/// </summary>
public sealed class ImportOperation<T, TService> : Operation where T : class where TService : class
{
	internal bool Enabled;
	internal int MaxRowCount = 1000;
	internal long MaxBodyBytes = 1024 * 1024;
	internal bool Partial;

	internal override bool HasCall => Enabled;

	/// <summary>Turns the route on.</summary>
	public ImportOperation<T, TService> Use()
	{
		Enabled = true;
		return this;
	}

	/// <summary>The most rows a request may carry (1000 unless said); more is a <c>400</c>.</summary>
	public ImportOperation<T, TService> MaxRows(int rows)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
		MaxRowCount = rows;
		return this;
	}

	/// <summary>The most bytes a request may carry (1 MiB unless said); more is a <c>413</c>.</summary>
	public ImportOperation<T, TService> MaxBytes(long bytes)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(bytes, 1);
		MaxBodyBytes = bytes;
		return this;
	}

	/// <summary>Makes the valid rows and reports the ones that are not (<c>207</c>), instead of making none when one is not valid.</summary>
	public ImportOperation<T, TService> AcceptValid()
	{
		Partial = true;
		return this;
	}
}

internal sealed record ImportRow<T>(int Number, T? Item, Dictionary<string, List<string>> Errors) where T : class;

internal static partial class ImportReader
{
	[GeneratedRegex(@"^-?\d+(\.\d+)?([eE][+-]?\d+)?$")]
	private static partial Regex Number();

	private static readonly HashSet<Type> Numeric =
	[
		typeof(byte),
		typeof(sbyte),
		typeof(short),
		typeof(ushort),
		typeof(int),
		typeof(uint),
		typeof(long),
		typeof(ulong),
		typeof(float),
		typeof(double),
		typeof(decimal)
	];

	private static readonly HashSet<Type> Texty =
	[
		typeof(string),
		typeof(Guid),
		typeof(DateOnly),
		typeof(DateTime),
		typeof(DateTimeOffset),
		typeof(TimeOnly),
		typeof(TimeSpan),
		typeof(Uri)
	];

	/// <summary>Rows of newline-delimited JSON. A line that is not an object of this entity is a row with an error, and the rest are read.</summary>
	public static List<ImportRow<T>> Ndjson<T>(string text, JsonTypeInfo<T> info) where T : class
	{
		var rows = new List<ImportRow<T>>();
		foreach (var line in text.Split('\n'))
		{
			if (line.Trim().Length == 0)
				continue;
			rows.Add(Deserialized(rows.Count + 1, () => JsonSerializer.Deserialize(line, info), null));
		}
		return rows;
	}

	/// <summary>Rows of CSV (RFC 4180: quotes, doubled quotes, line breaks inside quotes). Null when a column names no member of the entity, with the name in <paramref name="unknown"/>.</summary>
	public static List<ImportRow<T>>? Csv<T>(string text, JsonTypeInfo<T> info, out string? unknown) where T : class
	{
		unknown = null;
		var records = Parse(text);
		if (records.Count == 0)
			return [];
		var header = records[0];
		var properties = new JsonPropertyInfo?[header.Count];
		for (var i = 0; i < header.Count; i++)
		{
			properties[i] = info.Properties.FirstOrDefault(p => string.Equals(p.Name, header[i].Trim(), StringComparison.OrdinalIgnoreCase));
			if (properties[i] is null)
			{
				unknown = header[i];
				return null;
			}
		}
		var rows = new List<ImportRow<T>>();
		for (var r = 1; r < records.Count; r++)
		{
			var cells = records[r];
			var errors = new Dictionary<string, List<string>>();
			var obj = new JsonObject();
			for (var c = 0; c < properties.Length && c < cells.Count; c++)
			{
				var property = properties[c]!;
				if (cells[c].Length == 0)
					continue;
				if (Cell(cells[c], property.PropertyType) is { } node)
					obj[property.Name] = node;
				else
					Add(errors, property.Name, $"'{property.Name}' is not a value this column can hold.");
			}
			if (cells.Count > properties.Length)
				Add(errors, "", "The row has more cells than the header has columns.");
			rows.Add(errors.Count > 0 ? new ImportRow<T>(r, null, errors) : Deserialized(r, () => JsonSerializer.Deserialize(obj, info), obj));
		}
		return rows;
	}

	// a cell as the JSON of its member's type, which the entity's own converters then read: nothing here knows the entity
	private static JsonNode? Cell(string cell, Type type)
	{
		type = Nullable.GetUnderlyingType(type) ?? type;
		if (type == typeof(bool))
			return bool.TryParse(cell.Trim(), out var flag) ? JsonValue.Create(flag) : null;
		if (Numeric.Contains(type) || (type.IsEnum && Number().IsMatch(cell.Trim())))
			return Number().IsMatch(cell.Trim()) ? JsonNode.Parse(cell.Trim()) : null;
		return Texty.Contains(type) || type.IsEnum ? JsonValue.Create(cell) : null;
	}

	private static ImportRow<T> Deserialized<T>(int number, Func<T?> read, JsonObject? _) where T : class
	{
		try
		{
			return read() is { } item
				? new ImportRow<T>(number, item, [])
				: new ImportRow<T>(number, null, new Dictionary<string, List<string>> { [""] = ["The row is empty."] });
		}
		catch (JsonException e)
		{
			var member = e.Path?.TrimStart('$', '.') ?? "";
			return new ImportRow<T>(
				number,
				null,
				new Dictionary<string, List<string>> { [member] = [member.Length > 0 ? $"'{member}' is not valid." : "The row is not valid."] }
			);
		}
		catch (InvalidOperationException)
		{
			return new ImportRow<T>(number, null, new Dictionary<string, List<string>> { [""] = ["The row is not valid."] });
		}
	}

	private static void Add(Dictionary<string, List<string>> errors, string key, string message)
	{
		if (!errors.TryGetValue(key, out var list))
			errors[key] = list = [];
		list.Add(message);
	}

	/// <summary>Records of cells. A blank line is skipped; a quote opens only at the start of a cell.</summary>
	internal static List<List<string>> Parse(string text)
	{
		var records = new List<List<string>>();
		var row = new List<string>();
		var cell = new StringBuilder();
		var quoted = false;
		var started = false;
		if (text.Length > 0 && text[0] == '\uFEFF')
			text = text[1..];
		for (var i = 0; i < text.Length; i++)
		{
			var c = text[i];
			if (quoted)
			{
				if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
				{
					_ = cell.Append('"');
					i++;
				}
				else if (c == '"')
					quoted = false;
				else
					_ = cell.Append(c);
				continue;
			}
			switch (c)
			{
				case '"' when cell.Length == 0 && !started:
					quoted = true;
					started = true;
					break;
				case ',':
					row.Add(cell.ToString());
					_ = cell.Clear();
					started = false;
					break;
				case '\r':
					break;
				case '\n':
					if (row.Count > 0 || cell.Length > 0 || started)
					{
						row.Add(cell.ToString());
						records.Add(row);
					}
					row = [];
					_ = cell.Clear();
					started = false;
					break;
				default:
					_ = cell.Append(c);
					started = true;
					break;
			}
		}
		if (row.Count > 0 || cell.Length > 0 || started)
		{
			row.Add(cell.ToString());
			records.Add(row);
		}
		return records;
	}
}
