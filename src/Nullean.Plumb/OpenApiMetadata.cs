using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http.Metadata;

namespace Nullean.Plumb;

internal sealed class IdDescription(ParameterInfo parameter) : IParameterBindingMetadata
{
	public string Name => "id";
	public bool HasTryParse => true;
	public bool HasBindAsync => false;
	public ParameterInfo ParameterInfo => parameter;
	public bool IsOptional => false;
}

internal sealed class QueryDescription(QueryParameter query) : IParameterBindingMetadata
{
	public string Name => JsonNamingPolicy.CamelCase.ConvertName(query.Name);
	public bool HasTryParse => true;
	public bool HasBindAsync => false;
	public ParameterInfo ParameterInfo => query.Parameter;
	public bool IsOptional => true;
}

internal sealed class ResponseDescription(Type? type, int status, string contentType = "application/json") : IProducesResponseTypeMetadata
{
	public Type? Type => type ?? typeof(void);
	public int StatusCode => status;
	public IEnumerable<string> ContentTypes => type is null ? [] : [contentType];
}

// Described as a bound parameter, never as IAcceptsMetadata: routing enforces that one, and would answer a form post (or any
// other content type) with a bare 415 before the handler could read it or say why not
internal sealed class BodyDescription(ParameterInfo parameter) : IParameterBindingMetadata
{
	public string Name => "body";
	public bool HasTryParse => false;
	public bool HasBindAsync => false;
	public ParameterInfo ParameterInfo => parameter;
	public bool IsOptional => false;
}

// the next two are what JsonRepresentation writes by hand, as types a description can name
internal sealed record Noticed<T>(T Value, IReadOnlyList<Notice> Notices) where T : class;

internal sealed record Notice(
	[property: JsonPropertyName("member")] string? Member,
	[property: JsonPropertyName("constraintId")] string? ConstraintId,
	[property: JsonPropertyName("severity")] string Severity,
	[property: JsonPropertyName("message")] string Message
);

/// <summary>
/// JSON metadata for the types only a description needs. The app's context cannot name them, so it is built here, once the
/// mapper knows the entity, without reflection.
/// </summary>
internal sealed class DescribedTypes : IJsonTypeInfoResolver
{
	private readonly ConcurrentDictionary<Type, Func<JsonSerializerOptions, JsonTypeInfo>> _types = new();

	public JsonTypeInfo? GetTypeInfo(Type type, JsonSerializerOptions options) => _types.TryGetValue(type, out var create) ? create(options) : null;

	public void Noticed<T>() where T : class =>
		_types[typeof(Noticed<T>)] =
			static options => Object<Noticed<T>>(
				options,
				Property<Noticed<T>, T>(options, "value", static n => n.Value),
				Property<Noticed<T>, IReadOnlyList<Notice>>(options, "notices", static n => n.Notices)
			);

	public void Paged<T>() where T : class
	{
		// the total, which the app's own context has no reason to know
		_types[typeof(long?)] =
			static options => JsonMetadataServices.CreateValueInfo<long?>(
				options,
				JsonMetadataServices.GetNullableConverter(JsonMetadataServices.CreateValueInfo<long>(options, JsonMetadataServices.Int64Converter))
			);
		_types[typeof(Paged<T>)] =
			static options => Object<Paged<T>>(
				options,
				Property<Paged<T>, IReadOnlyList<T>>(options, "items", static p => p.Items),
				Property<Paged<T>, string?>(options, "next", static p => p.Next),
				Property<Paged<T>, long?>(options, "total", static p => p.Total)
			);
	}

	// a streamed list is written item by item, so the app has no reason to name the list
	public void List<T>() =>
		_types[typeof(IReadOnlyList<T>)] =
			static options => JsonMetadataServices.CreateIEnumerableInfo<IReadOnlyList<T>, T>(options, new JsonCollectionInfoValues<IReadOnlyList<T>>());

	// as names, which is what a query string is usually given
	public void Choice<TEnum>() where TEnum : struct, Enum =>
		_types[typeof(TEnum)] =
			static options => JsonMetadataServices.CreateValueInfo<TEnum>(options, new JsonStringEnumConverter<TEnum>().CreateConverter(typeof(TEnum), options));

	private static JsonTypeInfo<TObject> Object<TObject>(JsonSerializerOptions options, params JsonPropertyInfo[] properties) where TObject : notnull =>
		JsonMetadataServices.CreateObjectInfo(options, new JsonObjectInfoValues<TObject> { PropertyMetadataInitializer = _ => properties });

	private static JsonPropertyInfo Property<TObject, TValue>(JsonSerializerOptions options, string name, Func<TObject, TValue> get)
	{
		var property = JsonMetadataServices.CreatePropertyInfo(
			options,
			new JsonPropertyInfoValues<TValue>
			{
				IsProperty = true,
				IsPublic = true,
				DeclaringType = typeof(TObject),
				PropertyName = name,
				JsonPropertyName = name,
				Getter = o => get((TObject)o),
				// only ever written; a required property has to have one
				Setter = static (_, _) =>
				{ }
			}
		);
		property.IsRequired = true;
		// only the cursor is ever null
		property.IsGetNullable = property.IsSetNullable = typeof(TValue) == typeof(string) || Nullable.GetUnderlyingType(typeof(TValue)) is not null;
		return property;
	}
}
