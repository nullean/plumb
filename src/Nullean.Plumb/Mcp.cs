using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Nullean.Plumb;

/// <summary>What <c>app.MapMcp</c> serves, and to whom.</summary>
public sealed class McpOptions
{
	internal readonly HashSet<Type> Modules = [];
	internal bool All;
	internal bool Subscribe;

	/// <summary>The most a tool that gives a file will carry, in bytes: a larger file is a tool error, because the answer is held in memory and sent as one message. 1 MiB by default.</summary>
	public int MaxDownloadBytes { get; set; } = 1024 * 1024;
	internal readonly List<McpPrompt> Prompts = [];

	/// <summary>What the server calls itself to a client.</summary>
	public string ServerName { get; set; } = "plumb";

	public string ServerVersion { get; set; } = "1.0.0";

	/// <summary>Told to the agent once, on connecting: what this app is for and how to use its tools.</summary>
	public string? Instructions { get; set; }

	/// <summary>Origins, besides the app's own, whose browsers may call the server. A request with an <c>Origin</c> that is neither is refused, which is how a page on another site is kept from driving it.</summary>
	public HashSet<string> AllowedOrigins { get; } = CaseBlind();

	private static HashSet<string> CaseBlind()
	{
		var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		return set;
	}

	/// <summary>Offers a module's operations as tools. A module that is not named is not offered: an agent gets what the app chose.</summary>
	public McpOptions Include<TModule>() where TModule : class
	{
		_ = Modules.Add(typeof(TModule));
		return this;
	}

	/// <summary>
	/// Lets a client subscribe to a resource (<c>resources/subscribe</c>) and be told when it changes (<c>notifications/resources/updated</c>, on the stream a
	/// client opens with a <c>GET</c>), by the writes Plumb performs in this process. It keeps a session per client (<c>Mcp-Session-Id</c>) in memory, so with
	/// several instances a client must be kept to one; without it the server keeps nothing between requests.
	/// </summary>
	public McpOptions Subscriptions()
	{
		Subscribe = true;
		return this;
	}

	/// <summary>
	/// Offers a prompt: a ready-made instruction the client shows its user (<c>prompts/list</c>, <c>prompts/get</c>), such as "summarise this widget". <paramref name="text"/>
	/// is given the arguments the client sent, by name, and answers the message; a required argument that is missing is refused before it is called. Nothing is read
	/// for the prompt, so put into the text only what a user may see: a prompt is not a route, and its policies are not applied.
	/// </summary>
	public McpOptions Prompt(
		string name,
		string description,
		IReadOnlyList<McpPromptArgument> arguments,
		Func<IReadOnlyDictionary<string, string>, string> text
	)
	{
		Prompts.Add(new McpPrompt(name, description, arguments, text));
		return this;
	}

	/// <summary>A prompt without arguments.</summary>
	public McpOptions Prompt(string name, string description, Func<string> text) => Prompt(name, description, [], _ => text());

	/// <summary>Offers every module's operations.</summary>
	public McpOptions IncludeAll()
	{
		All = true;
		return this;
	}
}

/// <summary>An argument of a prompt, which the client asks its user for.</summary>
public sealed record McpPromptArgument(string Name, string Description, bool Required = true);

internal sealed record McpPrompt(
	string Name,
	string Description,
	IReadOnlyList<McpPromptArgument> Arguments,
	Func<IReadOnlyDictionary<string, string>, string> Text
);

public static partial class McpExtensions
{
	private const string Latest = "2025-06-18";
	private static readonly string[] Versions = [Latest, "2025-03-26"];

	/// <summary>
	/// Serves the Model Context Protocol (Streamable HTTP, JSON answers) at <paramref name="pattern"/>: the modules named in <paramref name="configure"/> are tools an
	/// agent can call, <c>notes_list</c>, <c>notes_get</c>, <c>notes_create</c>, <c>notes_update</c>, <c>notes_delete</c> and each action without input, with the entity's JSON schema as the
	/// input of a write. A tool call is the same request as the route's, run by the same code: validation, <c>422</c>/<c>409</c> problems (given back as tool errors an agent
	/// can act on), idempotency, versions and per-item rules are the module's. Who may call a tool is who may call its route: the endpoint's own policies are
	/// evaluated for the caller, and a tool the caller may not use is not listed. Put <c>.RequireAuthorization()</c> on this endpoint to ask for a sign-in first (an API
	/// key or a bearer token, as for the routes).
	/// </summary>
	/// <remarks>
	/// Tools and read-only resources (<c>plumb://notes</c> is the list, <c>plumb://notes/{id}</c> one item, each by the module's own list and show routes and rules), and prompts the app declares; no sessions and no server-sent events unless <c>Subscriptions()</c> is asked for. Downloads (<c>assets_content</c>) are tools too.
	/// </remarks>
	public static IEndpointConventionBuilder MapMcp(this IEndpointRouteBuilder app, string pattern = "/mcp", Action<McpOptions>? configure = null)
	{
		var options = new McpOptions();
		configure?.Invoke(options);
		var tools = new Lazy<IReadOnlyList<McpTool>>(() => McpTool.Find(app.ServiceProvider, options));
		var sessions = options.Subscribe ? new McpSessions(tools, app.ServiceProvider.GetService<ChangeFeeds>()) : null;
		return app.MapMethods(
			pattern,
			[HttpMethods.Post, HttpMethods.Get, HttpMethods.Delete],
			context => Serve(context, options, tools, sessions)
		).ExcludeFromDescription();
	}

	private static async Task Serve(HttpContext context, McpOptions options, Lazy<IReadOnlyList<McpTool>> tools, McpSessions? sessions)
	{
		if (!OriginAllowed(context, options))
		{
			context.Response.StatusCode = StatusCodes.Status403Forbidden;
			return;
		}
		McpSession? session = null;
		if (sessions is not null && context.Request.Headers["Mcp-Session-Id"].ToString() is { Length: > 0 } sent)
		{
			// a session that is not known (ended, or of another user) is a 404, which tells the client to start again
			if (sessions.Find(sent, context) is not { } found)
			{
				context.Response.StatusCode = StatusCodes.Status404NotFound;
				return;
			}
			session = found;
		}
		// without subscriptions nothing is streamed to a client and no session is kept, which the transport allows
		if (sessions is not null && HttpMethods.IsGet(context.Request.Method))
		{
			await McpSessions.Stream(context, session).ConfigureAwait(false);
			return;
		}
		if (sessions is not null && HttpMethods.IsDelete(context.Request.Method))
		{
			if (session is not null)
				sessions.End(session);
			context.Response.StatusCode = session is null ? StatusCodes.Status400BadRequest : StatusCodes.Status204NoContent;
			return;
		}
		if (!HttpMethods.IsPost(context.Request.Method))
		{
			context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
			context.Response.Headers.Allow = HttpMethods.Post;
			return;
		}
		JsonNode? message;
		try
		{
			message = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted).ConfigureAwait(false);
			// a string that is not text (a lone surrogate) parses and cannot be read as a string later: writing it out says so here, once, for the whole message
			_ = message?.ToJsonString();
		}
		catch (Exception e) when (e is JsonException or InvalidOperationException)
		{
			await Reply(context, Error(null, -32700, "Parse error")).ConfigureAwait(false);
			return;
		}
		if (message is not JsonObject request || request["method"]?.GetValue<string>() is not { } method)
		{
			// answers and batches have no place here; an answer to nothing is accepted and ignored
			if (message is JsonObject { } response && response["method"] is null && (response["result"] is not null || response["error"] is not null))
			{
				context.Response.StatusCode = StatusCodes.Status202Accepted;
				return;
			}
			await Reply(context, Error(null, -32600, "Invalid request")).ConfigureAwait(false);
			return;
		}
		var id = request["id"]?.DeepClone();
		// a notification has no id and is not answered
		if (id is null)
		{
			context.Response.StatusCode = StatusCodes.Status202Accepted;
			return;
		}
		var args = request["params"] as JsonObject;
		var answer = method switch
		{
			"initialize" => Result(id, Initialize(args, options)),
			"resources/subscribe" when sessions is not null => await sessions.SubscribeAsync(context, session, id, args, true).ConfigureAwait(false),
			"resources/unsubscribe" when sessions is not null => await sessions.SubscribeAsync(context, session, id, args, false).ConfigureAwait(false),
			"ping" => Result(id, new JsonObject()),
			"tools/list" => Result(id, new JsonObject { ["tools"] = await ListAsync(context, tools.Value).ConfigureAwait(false) }),
			"tools/call" => await CallAsync(context, id, args, tools.Value).ConfigureAwait(false),
			"resources/list" => Result(id, new JsonObject { ["resources"] = await Resources.ListAsync(context, tools.Value).ConfigureAwait(false) }),
			"resources/templates/list" =>
				Result(id, new JsonObject { ["resourceTemplates"] = await Resources.TemplatesAsync(context, tools.Value).ConfigureAwait(false) }),
			"prompts/list" when options.Prompts.Count > 0 => Result(id, new JsonObject { ["prompts"] = Prompts(options) }),
			"prompts/get" when options.Prompts.Count > 0 => Prompt(id, args, options),
			"resources/read" => await Resources.ReadAsync(context, id, args, tools.Value).ConfigureAwait(false),
			_ => Error(id, -32601, $"Method not found: {method}")
		};
		if (sessions is not null && method == "initialize")
			context.Response.Headers["Mcp-Session-Id"] = sessions.Start(context).Id;
		await Reply(context, answer).ConfigureAwait(false);
	}

	private static JsonArray Prompts(McpOptions options)
	{
		var list = new JsonArray();
		foreach (var prompt in options.Prompts)
		{
			var arguments = new JsonArray();
			foreach (var argument in prompt.Arguments)
				arguments.Add((JsonNode?)new JsonObject { ["name"] = argument.Name, ["description"] = argument.Description, ["required"] = argument.Required });
			list.Add((JsonNode?)new JsonObject { ["name"] = prompt.Name, ["description"] = prompt.Description, ["arguments"] = arguments });
		}
		return list;
	}

	private static JsonObject Prompt(JsonNode id, JsonObject? args, McpOptions options)
	{
		if (
			args?["name"] is not JsonValue name || !name.TryGetValue<string>(out var asked) ||
			options.Prompts.FirstOrDefault(p => p.Name == asked) is not { } prompt
		)
			return Error(id, -32602, "Unknown prompt.");
		var given = new Dictionary<string, string>(StringComparer.Ordinal);
		if (args["arguments"] is JsonObject sent)
		{
			foreach (var (key, value) in sent)
			{
				if (value is JsonValue text && text.TryGetValue<string>(out var some))
					given[key] = some;
			}
		}
		if (prompt.Arguments.FirstOrDefault(a => a.Required && !given.ContainsKey(a.Name)) is { } missing)
			return Error(id, -32602, $"The argument '{missing.Name}' is needed.");
		var message = new JsonObject { ["role"] = "user", ["content"] = new JsonObject { ["type"] = "text", ["text"] = prompt.Text(given) } };
		return Result(id, new JsonObject { ["description"] = prompt.Description, ["messages"] = new JsonArray(message) });
	}

	private static bool OriginAllowed(HttpContext context, McpOptions options)
	{
		if (context.Request.Headers.Origin.ToString() is not { Length: > 0 } origin)
			return true;
		if (options.AllowedOrigins.Contains(origin))
			return true;
		return Uri.TryCreate(origin, UriKind.Absolute, out var uri) && string.Equals(
			uri.Authority,
			context.Request.Host.Value,
			StringComparison.OrdinalIgnoreCase
		);
	}

	private static JsonObject Initialize(JsonObject? args, McpOptions options)
	{
		var asked = args?["protocolVersion"]?.GetValue<string>();
		var result = new JsonObject
		{
			["protocolVersion"] = asked is not null && Versions.Contains(asked) ? asked : Latest,
			["capabilities"] = new JsonObject
			{
				["tools"] = new JsonObject { ["listChanged"] = false },
				["resources"] = new JsonObject { ["subscribe"] = options.Subscribe, ["listChanged"] = false }
			},
			["serverInfo"] = new JsonObject { ["name"] = options.ServerName, ["version"] = options.ServerVersion }
		};
		if (options.Prompts.Count > 0)
			result["capabilities"]!["prompts"] = new JsonObject { ["listChanged"] = false };
		if (options.Instructions is { Length: > 0 } instructions)
			result["instructions"] = instructions;
		return result;
	}

	private static async Task<JsonArray> ListAsync(HttpContext context, IReadOnlyList<McpTool> tools)
	{
		var list = new JsonArray();
		foreach (var tool in tools)
		{
			if (await tool.MayCallAsync(context).ConfigureAwait(false))
				list.Add((JsonNode?)tool.Describe(context.RequestServices.GetRequiredService<IOptions<HttpJsonOptions>>().Value.SerializerOptions));
		}
		return list;
	}

	private static async Task<JsonObject> CallAsync(HttpContext context, JsonNode id, JsonObject? args, IReadOnlyList<McpTool> tools)
	{
		if (args?["name"]?.GetValue<string>() is not { } name || tools.FirstOrDefault(t => t.Name == name) is not { } tool)
			return Error(id, -32602, "Unknown tool.");
		if (!await tool.MayCallAsync(context).ConfigureAwait(false))
			return Result(id, Failure("You may not use this tool."));
		return Result(id, await tool.CallAsync(context, args["arguments"] as JsonObject ?? []).ConfigureAwait(false));
	}

	internal static JsonObject Failure(string text) =>
		new() { ["isError"] = true, ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) };

	private static JsonObject Result(JsonNode id, JsonNode result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

	private static JsonObject Error(JsonNode? id, int code, string message) =>
		new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };

	private static Task Reply(HttpContext context, JsonObject body)
	{
		context.Response.ContentType = "application/json";
		return context.Response.WriteAsync(body.ToJsonString(), Encoding.UTF8, context.RequestAborted);
	}
}

internal sealed partial class McpTool
{
	private static readonly Type ModuleBase = typeof(Module<,,>);
	private readonly RouteEndpoint _endpoint;
	private readonly string[] _parameters;
	private readonly Type? _body;
	private readonly string _method;
	private readonly string _description;
	private readonly bool _list;

	private McpTool(string name, string description, string method, RouteEndpoint endpoint, string[] parameters, Type? body, bool list) =>
		(Name, _description, _method, _endpoint, _parameters, _body, _list) = (name, description, method, endpoint, parameters, body, list);

	public string Name { get; }

	/// <summary>The module's name in a resource address: its route without the slashes, <c>widgets</c> or <c>shops_orders</c>.</summary>
	public string Plural { get; private init; } = "";

	/// <summary>The type of the module's item, which its change feed is of.</summary>
	public Type? Entity { get; private init; }

	/// <summary>The verb of the route: list, get, create, update, patch, delete or action.</summary>
	public string Verb { get; private init; } = "";

	public string[] Parameters => _parameters;

	internal int MaxBytes { get; set; } = int.MaxValue;

	public string Description => _description;

	[GeneratedRegex(@"\{\*{0,2}([A-Za-z_]\w*)[^}]*\}")]
	private static partial Regex Parameter();

	public static IReadOnlyList<McpTool> Find(IServiceProvider services, McpOptions options)
	{
		var tools = new List<McpTool>();
		foreach (var endpoint in services.GetServices<EndpointDataSource>().SelectMany(d => d.Endpoints).OfType<RouteEndpoint>())
		{
			if (endpoint.Metadata.GetMetadata<ModuleEndpoint>() is not { } module || !(options.All || options.Modules.Contains(module.Module)))
				continue;
			var raw = endpoint.RoutePattern.RawText ?? "";
			foreach (var method in endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
			{
				if (Shape(module, raw, method) is { } shape)
				{
					var tool = Make(module, endpoint, raw, method, shape);
					tool.MaxBytes = options.MaxDownloadBytes;
					tools.Add(tool);
				}
			}
		}
		return [.. tools.OrderBy(t => t.Name, StringComparer.Ordinal)];
	}

	// what the route is to an agent: the verb it would say, and the name of the action when it is one
	private static (string Verb, string Subject)? Shape(ModuleEndpoint module, string raw, string method)
	{
		if (!raw.StartsWith(module.BasePath, StringComparison.Ordinal))
			return null;
		var rest = raw[module.BasePath.Length..].Trim('/');
		var segments = rest.Length == 0 ? [] : rest.Split('/');
		var item = segments.Length == 1 && segments[0].StartsWith('{');
		return (method, segments.Length) switch
		{
			("GET", 0) => ("list", ""),
			("POST", 0) => ("create", ""),
			("GET", 1) when item => ("get", ""),
			("PUT", 1) when item => ("update", ""),
			("PATCH", 1) when item => ("patch", ""),
			("DELETE", 1) when item => ("delete", ""),
			("GET", 2) when segments[0].StartsWith('{') && module.Operations.Downloads.Contains(segments[1]) => ("download", segments[1]),
			("POST", 2) when segments[0].StartsWith('{') && module.Operations.UploadRoutes.Contains(segments[1]) => ("upload", segments[1]),
			("POST", 1) when !item && (module.Operations.CollectionActions.Contains(segments[0]) || module.Operations.InputActions.ContainsKey(segments[0])) =>
				("action", segments[0]),
			("POST", 2) when segments[0].StartsWith('{') &&
				(module.Operations.ItemActions.Contains(segments[1]) || module.Operations.InputActions.ContainsKey(segments[1])) => ("action", segments[1]),
			_ => null
		};
	}

	private static McpTool Make(ModuleEndpoint module, RouteEndpoint endpoint, string raw, string method, (string Verb, string Subject) shape)
	{
		var plural = module.BasePath.Trim('/').Replace('/', '_').Replace("{", "", StringComparison.Ordinal).Replace("}", "", StringComparison.Ordinal);
		var name = shape.Verb is "action" or "download" or "upload" ? $"{plural}_{shape.Subject}" : $"{plural}_{shape.Verb}";
		var subject = module.BasePath.Trim('/').Split('/')[^1];
		var description = shape.Verb switch
		{
			"list" => $"List {subject}.",
			"get" => $"Get one of {subject} by its id.",
			"create" => $"Create one of {subject}.",
			"update" => $"Replace one of {subject}.",
			"patch" => $"Change some of the fields of one of {subject}.",
			"delete" => $"Delete one of {subject}.",
			"upload" => $"Upload {shape.Subject.Replace('-', ' ')} to one of {subject}: the file as base64 in 'content'.",
			"download" => $"Download {shape.Subject.Replace('-', ' ')} of one of {subject}.",
			_ => $"{shape.Subject.Replace('-', ' ')}: an action on {subject}."
		};
		var parameters = Parameter().Matches(raw).Select(m => m.Groups[1].Value).ToArray();
		var body = shape.Verb is "create" or "update" or "patch"
			? EntityOf(module.Module)
			: shape.Verb == "action" && module.Operations.InputActions.TryGetValue(shape.Subject, out var input) ? input : null;
		return new McpTool(name, description, method, endpoint, parameters, body, shape.Verb == "list")
		{
			Plural = plural,
			Verb = shape.Verb,
			Entity = EntityOf(module.Module)
		};
	}

	private static Type? EntityOf(Type module)
	{
		for (var type = module; type is not null; type = type.BaseType)
		{
			if (type.IsGenericType && type.GetGenericTypeDefinition() == ModuleBase)
				return type.GetGenericArguments()[0];
		}
		return null;
	}

	public JsonObject Describe(JsonSerializerOptions json)
	{
		var properties = new JsonObject();
		var required = new JsonArray();
		foreach (var parameter in _parameters)
		{
			properties[parameter] = new JsonObject { ["type"] = "string", ["description"] = $"The {parameter} in the route." };
			required.Add((JsonNode?)JsonValue.Create(parameter));
		}
		if (_list)
			properties["query"] = new JsonObject
			{
				["type"] = "object",
				["description"] = "Query parameters of the list (filters, sort, cursor), as text.",
				["additionalProperties"] = new JsonObject { ["type"] = "string" }
			};
		if (Verb == "upload")
		{
			properties["content"] = new JsonObject { ["type"] = "string", ["description"] = "The file, as base64." };
			properties["contentType"] = new JsonObject
			{
				["type"] = "string",
				["description"] = "The file's media type; application/octet-stream when left out."
			};
			required.Add((JsonNode?)JsonValue.Create("content"));
		}
		if (_body is not null)
		{
			properties["body"] = Schema(json, _body);
			required.Add((JsonNode?)JsonValue.Create("body"));
		}
		return new JsonObject
		{
			["name"] = Name,
			["description"] = _description,
			["inputSchema"] = new JsonObject { ["type"] = "object", ["properties"] = properties, ["required"] = required }
		};
	}

	// from the type the app already serializes, so what an agent is told is what the module reads
	private static JsonNode Schema(JsonSerializerOptions options, Type type) => JsonSchemaExporter.GetJsonSchemaAsNode(options, type);

	public async ValueTask<bool> MayCallAsync(HttpContext context)
	{
		var metadata = _endpoint.Metadata;
		if (metadata.GetMetadata<IAllowAnonymous>() is not null)
			return true;
		var rules = metadata.GetOrderedMetadata<IAuthorizeData>();
		var policies = metadata.GetOrderedMetadata<AuthorizationPolicy>();
		if (rules.Count == 0 && policies.Count == 0)
			return true;
		var provider = context.RequestServices.GetRequiredService<IAuthorizationPolicyProvider>();
		var policy = await AuthorizationPolicy.CombineAsync(provider, rules, policies).ConfigureAwait(false);
		return policy is null || (await context
			.RequestServices
			.GetRequiredService<IAuthorizationService>()
			.AuthorizeAsync(context.User, null, policy)
			.ConfigureAwait(false)).Succeeded;
	}

	// a file as an agent can take it: text as text, anything else as a base64 blob with its type
	private static JsonObject File(byte[] bytes, string? contentType, string path)
	{
		var type = contentType?.Split(';')[0].Trim() ?? "application/octet-stream";
		var textual = type.StartsWith("text/", StringComparison.OrdinalIgnoreCase) || type.EndsWith(
			"json",
			StringComparison.OrdinalIgnoreCase
		) || type.EndsWith("xml", StringComparison.OrdinalIgnoreCase);
		if (textual)
		{
			try
			{
				return new JsonObject
				{
					["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = new UTF8Encoding(false, true).GetString(bytes) })
				};
			}
			catch (DecoderFallbackException) { }
		}
		var resource = new JsonObject { ["uri"] = "plumb://file" + path, ["mimeType"] = type, ["blob"] = Convert.ToBase64String(bytes) };
		return new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "resource", ["resource"] = resource }) };
	}

	public async Task<JsonObject> CallAsync(HttpContext caller, JsonObject arguments)
	{
		var path = Parameter().Replace(
			_endpoint.RoutePattern.RawText ?? "",
			m => arguments[m.Groups[1].Value] is JsonValue value ? Uri.EscapeDataString(value.ToString()) : ""
		);
		foreach (var parameter in _parameters)
		{
			if (arguments[parameter] is null)
				return McpExtensions.Failure($"'{parameter}' is needed.");
		}
		var context = new DefaultHttpContext { RequestServices = caller.RequestServices, User = caller.User, RequestAborted = caller.RequestAborted };
		context.Features.Set<IHttpResponseFeature>(new Microsoft.AspNetCore.Http.Features.HttpResponseFeature());
		// the tool is called for the tenant of the request that asks, and nobody else's
		if (!Tenancy.Lend(caller, context))
			return McpExtensions.Failure("The request has no tenant.");
		var request = context.Request;
		request.Method = _method;
		request.Scheme = caller.Request.Scheme;
		request.Host = caller.Request.Host;
		request.PathBase = caller.Request.PathBase;
		try
		{
			request.Path = path;
		}
		catch (InvalidOperationException)
		{
			// a NUL in an id ("%00") is no path: the request would be refused, so the call is
			return McpExtensions.Failure("An id is not valid.");
		}
		request.Headers.Accept = "application/json";
		if (_list && arguments["query"] is JsonObject query)
			request.QueryString = QueryString.Create(
				query.Where(q => q.Value is not null).Select(q => new KeyValuePair<string, StringValues>(q.Key, q.Value!.ToString()))
			);
		var values = new RouteValueDictionary();
		foreach (var parameter in _parameters)
			values[parameter] = arguments[parameter]!.ToString();
		request.RouteValues = values;
		if (_body is not null)
		{
			if (arguments["body"] is not JsonNode body)
				return McpExtensions.Failure("'body' is needed.");
			var bytes = Encoding.UTF8.GetBytes(body.ToJsonString());
			request.Body = new MemoryStream(bytes);
			request.ContentType = "application/json";
			request.ContentLength = bytes.Length;
		}
		else if (Verb == "upload")
		{
			if (arguments["content"] is not JsonValue { } content || !content.TryGetValue<string>(out var text64))
				return McpExtensions.Failure("'content' is needed: the file as base64.");
			var groups = text64.Length / 4;
			var bytes = new byte[(groups + 1) * 3];
			if (!Convert.TryFromBase64String(text64, bytes, out var written))
				return McpExtensions.Failure("'content' is not base64.");
			if (written > MaxBytes)
				return McpExtensions.Failure($"The file is larger than the {MaxBytes} bytes a tool carries.");
			request.Body = new MemoryStream(bytes, 0, written);
			request.ContentType = arguments["contentType"] is JsonValue { } type && type.TryGetValue<string>(out var given) && given.Length > 0
				? given
				: "application/octet-stream";
			request.ContentLength = written;
		}
		else if (_method == HttpMethods.Post)
			request.ContentLength = 0;
		using var output = new CappedStream(Verb == "download" ? MaxBytes : int.MaxValue);
		context.Response.Body = output;
		context.SetEndpoint(_endpoint);
		try
		{
			await _endpoint.RequestDelegate!(context).ConfigureAwait(false);
		}
		catch (TooLargeException)
		{
			return McpExtensions.Failure($"The file is larger than the {MaxBytes} bytes a tool carries.");
		}
		catch (Exception e) when (e is not OperationCanceledException)
		{
			// what a route would answer with a 500: an agent is told it failed, not how
			caller.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("Nullean.Plumb.Mcp").LogError(e, "The tool {Tool} failed.", Name);
			return McpExtensions.Failure("The tool failed.");
		}
		var status = context.Response.StatusCode;
		if (Verb == "download" && status < 400)
			return File(output.ToArray(), context.Response.ContentType, path);
		var text = Encoding.UTF8.GetString(output.ToArray());
		if (status >= 400)
			return McpExtensions.Failure(text.Length > 0 ? text : $"The call was refused with {status}.");
		var result = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text.Length > 0 ? text : "Done." }) };
		if (text.Length > 0 && context.Response.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) == true)
		{
			try
			{
				if (JsonNode.Parse(text) is JsonObject structured)
					result["structuredContent"] = structured;
			}
			catch (JsonException) { }
		}
		return result;
	}
}

/// <summary>The read-only resources of the modules that are tools: the list at <c>plumb://{module}</c> and one item at <c>plumb://{module}/{id}</c>.</summary>
internal static class Resources
{
	private const string Scheme = "plumb://";
	private const string Json = "application/json";

	// a list with a parameter in its route (a module under another) and an item with more than its id are not addressed by a plain address
	private static IEnumerable<McpTool> Lists(IReadOnlyList<McpTool> tools) => tools.Where(t => t.Verb == "list" && t.Parameters.Length == 0);

	private static IEnumerable<McpTool> Items(IReadOnlyList<McpTool> tools) => tools.Where(t => t.Verb == "get" && t.Parameters.Length == 1);

	public static async Task<JsonArray> ListAsync(HttpContext context, IReadOnlyList<McpTool> tools)
	{
		var list = new JsonArray();
		foreach (var tool in Lists(tools))
		{
			if (await tool.MayCallAsync(context).ConfigureAwait(false))
				list.Add(
					(JsonNode?)new JsonObject
					{
						["uri"] = Scheme + tool.Plural,
						["name"] = tool.Plural,
						["description"] = tool.Description,
						["mimeType"] = Json
					}
				);
		}
		return list;
	}

	public static async Task<JsonArray> TemplatesAsync(HttpContext context, IReadOnlyList<McpTool> tools)
	{
		var list = new JsonArray();
		foreach (var tool in Items(tools))
		{
			if (await tool.MayCallAsync(context).ConfigureAwait(false))
				list.Add(
					(JsonNode?)new JsonObject
					{
						["uriTemplate"] = $"{Scheme}{tool.Plural}/{{{tool.Parameters[0]}}}",
						["name"] = tool.Plural + "_item",
						["description"] = tool.Description,
						["mimeType"] = Json
					}
				);
		}
		return list;
	}

	/// <summary>The tool a resource address is, and the address in one spelling (an id escaped one way), which is what a subscription is kept by.</summary>
	public static (McpTool Tool, string Uri)? Resolve(string uri, IReadOnlyList<McpTool> tools)
	{
		if (!uri.StartsWith(Scheme, StringComparison.Ordinal))
			return null;
		var parts = uri[Scheme.Length..].Split('/');
		if (parts.Length == 1)
			return Lists(tools).FirstOrDefault(t => t.Plural == parts[0]) is { } list ? (list, Scheme + list.Plural) : null;
		if (parts.Length == 2 && parts[1].Length > 0 && Items(tools).FirstOrDefault(t => t.Plural == parts[0]) is { } item)
			return (item, $"{Scheme}{item.Plural}/{Uri.EscapeDataString(Uri.UnescapeDataString(parts[1]))}");
		return null;
	}

	/// <summary>The addresses a change of an item of <paramref name="entity"/> with this id updates: its list, and itself.</summary>
	public static IEnumerable<string> Changed(Type entity, string? id, IReadOnlyList<McpTool> tools)
	{
		foreach (var tool in tools.Where(t => t.Entity == entity))
		{
			if (Lists(tools).Contains(tool))
				yield return Scheme + tool.Plural;
			else if (id is not null && Items(tools).Contains(tool))
				yield return $"{Scheme}{tool.Plural}/{Uri.EscapeDataString(id)}";
		}
	}

	public static async Task<JsonObject> ReadAsync(HttpContext context, JsonNode id, JsonObject? args, IReadOnlyList<McpTool> tools)
	{
		if (args?["uri"] is not JsonValue value || !value.TryGetValue<string>(out var uri) || !uri.StartsWith(Scheme, StringComparison.Ordinal))
			return Error(id, -32602, "A resource is read by its uri.");
		var tool = Resolve(uri, tools)?.Tool;
		var arguments = new JsonObject();
		if (tool is { Verb: "get" })
			arguments[tool.Parameters[0]] = Uri.UnescapeDataString(uri[Scheme.Length..].Split('/')[1]);
		// the same answer for what is not there and what the caller may not see: which one it is is not theirs to learn
		if (tool is null || !await tool.MayCallAsync(context).ConfigureAwait(false))
			return Error(id, -32002, "Resource not found.");
		var result = await tool.CallAsync(context, arguments).ConfigureAwait(false);
		if (result["isError"]?.GetValue<bool>() == true)
			return Error(id, -32002, "Resource not found.");
		var text = result["content"]?[0]?["text"]?.GetValue<string>() ?? "";
		return new JsonObject
		{
			["jsonrpc"] = "2.0",
			["id"] = id,
			["result"] = new JsonObject { ["contents"] = new JsonArray(new JsonObject { ["uri"] = uri, ["mimeType"] = Json, ["text"] = text }) }
		};
	}

	private static JsonObject Error(JsonNode id, int code, string message) =>
		new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
}

internal sealed class McpSession(string id, string? user)
{
	public string Id { get; } = id;

	public string? User { get; } = user;

	// a client that does not read loses the oldest notices: a write is never slowed by it
	public Channel<string> Notices { get; } = Channel.CreateBounded<string>(new BoundedChannelOptions(256)
	{
		FullMode = BoundedChannelFullMode.DropOldest,
		SingleReader = true
	});

	// the address, and the tenant it was subscribed in
	public ConcurrentDictionary<string, string?> Subscriptions { get; } = new(StringComparer.Ordinal);

	public int Streaming;
}

/// <summary>The sessions of <c>McpOptions.Subscriptions()</c>: who is told what, when a module's item is written.</summary>
internal sealed class McpSessions
{
	private readonly ConcurrentDictionary<string, McpSession> _sessions = new(StringComparer.Ordinal);
	private readonly Lazy<IReadOnlyList<McpTool>> _tools;

	public McpSessions(Lazy<IReadOnlyList<McpTool>> tools, ChangeFeeds? feeds)
	{
		_tools = tools;
		feeds?.Changed += OnChanged;
	}

	private static string? Who(HttpContext context) => context.User.Identity?.IsAuthenticated == true ? context.User.Identity.Name : null;

	public McpSession Start(HttpContext context)
	{
		var session = new McpSession(Guid.NewGuid().ToString("N"), Who(context));
		_ = _sessions.TryAdd(session.Id, session);
		return session;
	}

	public McpSession? Find(string id, HttpContext context) =>
		_sessions.TryGetValue(id, out var session) && string.Equals(session.User, Who(context), StringComparison.Ordinal) ? session : null;

	public void End(McpSession session)
	{
		_ = _sessions.TryRemove(session.Id, out _);
		_ = session.Notices.Writer.TryComplete();
	}

	public async Task<JsonObject> SubscribeAsync(HttpContext context, McpSession? session, JsonNode id, JsonObject? args, bool on)
	{
		if (session is null)
			return Error(id, -32602, "Subscribing needs the session of initialize: send its Mcp-Session-Id.");
		if (args?["uri"] is not JsonValue value || !value.TryGetValue<string>(out var uri) || Resources.Resolve(uri, _tools.Value) is not { } found)
			return Error(id, -32002, "Resource not found.");
		// as a read is: what the caller may not see is not there
		if (!await found.Tool.MayCallAsync(context).ConfigureAwait(false))
			return Error(id, -32002, "Resource not found.");
		// a subscription is of the tenant that made it
		if (!Tenancy.TryEnter(context))
			return Error(id, -32002, "Resource not found.");
		if (on)
			session.Subscriptions[found.Uri] = Tenancy.Of(context);
		else
			_ = session.Subscriptions.TryRemove(found.Uri, out _);
		return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = new JsonObject() };
	}

	private void OnChanged(Type entity, string? id, string? tenant)
	{
		List<string>? addresses = null;
		foreach (var session in _sessions.Values)
		{
			if (session.Subscriptions.IsEmpty)
				continue;
			addresses ??= [.. Resources.Changed(entity, id, _tools.Value)];
			foreach (var address in addresses)
			{
				if (session.Subscriptions.TryGetValue(address, out var subscribedIn) && string.Equals(subscribedIn, tenant, StringComparison.Ordinal))
					_ = session
						.Notices
						.Writer
						.TryWrite(
							new JsonObject
							{
								["jsonrpc"] = "2.0",
								["method"] = "notifications/resources/updated",
								["params"] = new JsonObject { ["uri"] = address }
							}.ToJsonString()
						);
			}
		}
	}

	// the stream a client opens with a GET: what happens to what it subscribed to, as server-sent events, until it goes away
	public static async Task Stream(HttpContext context, McpSession? session)
	{
		if (session is null)
		{
			context.Response.StatusCode = StatusCodes.Status400BadRequest;
			return;
		}
		if (Interlocked.Exchange(ref session.Streaming, 1) == 1)
		{
			context.Response.StatusCode = StatusCodes.Status409Conflict;
			return;
		}
		try
		{
			context.Response.ContentType = "text/event-stream";
			context.Response.Headers.CacheControl = "no-cache";
			await context.Response.Body.FlushAsync(context.RequestAborted).ConfigureAwait(false);
			await foreach (var notice in session.Notices.Reader.ReadAllAsync(context.RequestAborted).ConfigureAwait(false))
			{
				await context.Response.WriteAsync($"event: message\ndata: {notice}\n\n", context.RequestAborted).ConfigureAwait(false);
				await context.Response.Body.FlushAsync(context.RequestAborted).ConfigureAwait(false);
			}
		}
		catch (OperationCanceledException) { }
		finally
		{
			_ = Interlocked.Exchange(ref session.Streaming, 0);
		}
	}

	private static JsonObject Error(JsonNode id, int code, string message) =>
		new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
}

internal sealed class TooLargeException : Exception;

// holds what a route writes, up to a limit: a file larger than a tool carries is refused as it is written and not after it is all in memory
internal sealed class CappedStream(int limit) : MemoryStream
{
	private void Check(int more)
	{
		if (Length + more > limit)
			throw new TooLargeException();
	}

	public override void Write(byte[] buffer, int offset, int count)
	{
		Check(count);
		base.Write(buffer, offset, count);
	}

	public override void Write(ReadOnlySpan<byte> buffer)
	{
		Check(buffer.Length);
		base.Write(buffer);
	}

	public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
	{
		Check(buffer.Length);
		return base.WriteAsync(buffer, cancellationToken);
	}

	public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
	{
		Check(count);
		return base.WriteAsync(buffer, offset, count, cancellationToken);
	}
}
