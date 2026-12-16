using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Nullean.Plumb.SourceGenerators;

/// <summary>Writes the <c>{Entity}Client</c> of a module marked <c>[GenerateClient]</c>, from what its Configure declares.</summary>
internal sealed class ClientWriter(Compilation compilation, ModuleInfo module, RouteShape routes)
{
	private const string Token = "global::System.Threading.CancellationToken";
	private const string Task = "global::System.Threading.Tasks.Task";

	private readonly StringBuilder _body = new();
	private readonly HashSet<string> _taken = [];
	private readonly string _entity = Discovery.Full(module.Entity);
	private readonly List<InvocationExpressionSyntax> _calls =
	[
		.. module
			.Module
			.GetMembers("Configure")
			.OfType<IMethodSymbol>()
			.SelectMany(m => m.DeclaringSyntaxReferences)
			.SelectMany(r => r.GetSyntax().DescendantNodes().OfType<InvocationExpressionSyntax>())
	];

	public static bool Wanted(ModuleInfo module) =>
		module
			.Module
			.GetAttributes()
			.Any(a => a.AttributeClass?.Name == "GenerateClientAttribute" && a.AttributeClass.ContainingNamespace.ToDisplayString() == "Nullean.Plumb");

	public string Write(List<Act> actions, string visibility)
	{
		var idempotent = _calls.Any(c => c.Expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "Idempotent", Expression: IdentifierNameSyntax });
		var versioned = _calls.Any(c => Member(c) == "Version");

		List();
		if (Declared("Show", out _))
			Show(versioned);
		if (Declared("Create", out var create))
			Create(versioned, idempotent || create.Contains("Idempotent"));
		if (Declared("Update", out _))
			Update(versioned);
		if (Declared("Patch", out _))
			Patch(versioned);
		if (Declared("Delete", out _))
			Delete(versioned);
		if (Declared("Events", out var events) && !events.Contains("Fragment"))
			Events();
		foreach (var action in actions)
			Action(action, idempotent);
		foreach (var download in Named("Download"))
			Download(download);

		var name = $"{module.Entity.Name}Client";
		var source = new StringBuilder();
		source.AppendLine($"/// <summary>Calls <see cref=\"{module.Module.Name}\"/> over HTTP.</summary>");
		source.AppendLine(
			$"{visibility} sealed class {name}(global::System.Net.Http.HttpClient http, global::System.Text.Json.JsonSerializerOptions json) : global::Nullean.Plumb.ModuleClient(http, json)"
		);
		source.AppendLine("{");
		source.Append(_body);
		source.AppendLine("}");
		return source.ToString();
	}

	private static string? Member(InvocationExpressionSyntax call) => (call.Expression as MemberAccessExpressionSyntax)?.Name.Identifier.Text;

	// every method called on an operation, as in f.List.Query<Search>().UsePaged(...): empty when nothing is, or it is replaced
	private bool Declared(string operation, out List<string> chain)
	{
		chain = [];
		foreach (var call in _calls)
		{
			var names = Chain(call, out var root);
			if (root == operation)
				chain.AddRange(names);
		}
		return chain.Any(n => n.StartsWith("Use", System.StringComparison.Ordinal)) && !chain.Contains("Replace");
	}

	// the methods of one fluent expression, and the property of the builder it starts at
	private static List<string> Chain(ExpressionSyntax expression, out string? root)
	{
		var names = new List<string>();
		root = null;
		while (true)
		{
			switch (expression)
			{
				case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access }:
					names.Add(access.Name.Identifier.Text);
					expression = access.Expression;
					break;
				case MemberAccessExpressionSyntax property:
					root = property.Name.Identifier.Text;
					return names;
				default:
					return names;
			}
		}
	}

	// the invocations that declare a named operation, such as f.Download("content")
	private IEnumerable<(string Name, InvocationExpressionSyntax Call)> Named(string method)
	{
		foreach (var call in _calls.Where(c => Member(c) == method))
		{
			var argument = call.ArgumentList.Arguments.FirstOrDefault()?.Expression;
			if (argument is not null && compilation.GetSemanticModel(call.SyntaxTree).GetConstantValue(argument).Value is string name)
				yield return (name, call);
		}
	}

	// what is chained onto a declaration: f.Action("x").When(...).Use(...) gives When and Use
	private static IEnumerable<InvocationExpressionSyntax> Onto(InvocationExpressionSyntax call)
	{
		SyntaxNode node = call;
		while (node.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax outer })
		{
			yield return outer;
			node = outer;
		}
	}

	private static string Pascal(string name) =>
		string.Concat(name.Split('-').Where(w => w.Length > 0).Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1)));

	private static string Arguments(params string[] arguments) => string.Join(", ", arguments.Where(a => a.Length > 0));

	private void Method(string signature, string expression) => _body.AppendLine($"\tpublic {signature} =>\n\t\t{expression};\n");

	private void List()
	{
		if (!Declared("List", out var chain) || !_taken.Add("ListAsync"))
			return;
		var query = Discovery.Queries(compilation, module).FirstOrDefault();
		var path = routes.ClientList;
		if (query is not null)
		{
			foreach (var property in Discovery.QueryProperties(query))
				path = $"Query({path}, \"{property.Name}\", query.{Discovery.Escape(property.Name)})";
		}
		var parameters = Arguments(routes.ParentParameters, query is null ? "" : $"{Discovery.Full(query)} query");
		if (chain.Contains("UseStream"))
		{
			Method(
				$"global::System.Collections.Generic.IAsyncEnumerable<{_entity}> ListAsync({Arguments(parameters, $"{Token} cancellation = default")})",
				$"Stream<{_entity}>({path}, cancellation)"
			);
			return;
		}
		var paged = chain.Any(n => n.StartsWith("UsePaged", System.StringComparison.Ordinal));
		var result = paged ? $"global::Nullean.Plumb.Paged<{_entity}>" : $"global::System.Collections.Generic.IReadOnlyList<{_entity}>";
		var read = paged ? $"ReadPage<{_entity}>" : $"Read<{result}>";
		Method(
			$"async {Task}<{result}> ListAsync({Arguments(parameters, $"{Token} cancellation = default")})",
			$"await {read}((await Send(global::System.Net.Http.HttpMethod.Get, {path}, null, cancellation))!, cancellation)"
		);
	}

	private void Show(bool versioned)
	{
		var (result, read) = Item(versioned);
		_ = _taken.Add("ShowAsync");
		Method(
			$"async {Task}<{result}?> ShowAsync({Arguments(routes.ItemParameters, $"{Token} cancellation = default")})",
			$"await Send(global::System.Net.Http.HttpMethod.Get, {routes.ClientItem}, null, cancellation, missing: true) is {{ }} response ? await {read}(response, cancellation) : null"
		);
	}

	private (string Result, string Read) Item(bool versioned) =>
		versioned ? ($"global::Nullean.Plumb.Versioned<{_entity}>", $"ReadVersioned<{_entity}>") : (_entity, $"Read<{_entity}>");

	private void Create(bool versioned, bool idempotent)
	{
		var (result, read) = Item(versioned);
		_ = _taken.Add("CreateAsync");
		var key = idempotent ? "string? idempotencyKey = null" : "";
		Method(
			$"async {Task}<{result}> CreateAsync({Arguments(routes.ParentParameters, $"{_entity} value", key, $"{Token} cancellation = default")})",
			$"await {read}((await Send(global::System.Net.Http.HttpMethod.Post, {routes.ClientList}, Body(value), cancellation{(idempotent ? ", idempotencyKey: idempotencyKey" : "")}))!, cancellation)"
		);
	}

	private void Update(bool versioned)
	{
		var (result, read) = Item(versioned);
		_ = _taken.Add("UpdateAsync");
		Method(
			$"async {Task}<{result}?> UpdateAsync({Arguments(routes.ItemParameters, $"{_entity} value", versioned ? "string version" : "", $"{Token} cancellation = default")})",
			$"await Send(global::System.Net.Http.HttpMethod.Put, {routes.ClientItem}, Body(value), cancellation, {(versioned ? "version, " : "")}missing: true) is {{ }} response ? await {read}(response, cancellation) : null"
		);
	}

	private void Patch(bool versioned)
	{
		var (result, read) = Item(versioned);
		_ = _taken.Add("PatchAsync");
		Method(
			$"async {Task}<{result}?> PatchAsync({Arguments(routes.ItemParameters, "global::System.Text.Json.Nodes.JsonObject changes", versioned ? "string version" : "", $"{Token} cancellation = default")})",
			$"await Send(new global::System.Net.Http.HttpMethod(\"PATCH\"), {routes.ClientItem}, MergePatch(changes), cancellation, {(versioned ? "version, " : "")}missing: true) is {{ }} response ? await {read}(response, cancellation) : null"
		);
	}

	private void Delete(bool versioned)
	{
		_ = _taken.Add("DeleteAsync");
		Method(
			$"async {Task}<bool> DeleteAsync({Arguments(routes.ItemParameters, versioned ? "string version" : "", $"{Token} cancellation = default")})",
			$"await Send(global::System.Net.Http.HttpMethod.Delete, {routes.ClientItem}, null, cancellation, {(versioned ? "version, " : "")}missing: true) is not null"
		);
	}

	private void Events()
	{
		if (!_taken.Add("EventsAsync"))
			return;
		Method(
			$"global::System.Collections.Generic.IAsyncEnumerable<{_entity}> EventsAsync({Arguments(routes.ParentParameters, $"{Token} cancellation = default")})",
			$"Events<{_entity}>({routes.ClientList} + \"/events\", cancellation)"
		);
	}

	private void Action(Act action, bool moduleIdempotent)
	{
		// the names include downloads, which are read rather than posted
		if (Named("Download").Any(d => d.Name == action.Name))
			return;
		var method = Pascal(action.Name) + "Async";
		if (!_taken.Add(method))
			return;
		// a state machine's action is declared with its trigger, so it is found by the name the trigger gives
		var declarations = Named("Action")
			.Concat(Named("CollectionAction"))
			.Concat(Named("Upload"))
			.Where(d => d.Name == action.Name)
			.Select(d => d.Call)
			.Concat(_calls.Where(c => Member(c) == "Action" && Discovery.TriggerOf(compilation, c) == action.Name));
		var declaration = declarations.FirstOrDefault();
		var onto = declaration is null ? [] : Onto(declaration).ToList();
		if (onto.Any(c => Member(c) == "Replace"))
			return;

		var upload = declaration is not null && Member(declaration) == "Upload";
		var idempotent = !upload && (moduleIdempotent || onto.Any(c => Member(c) == "Idempotent"));
		var parameters = action.Collection ? routes.ParentParameters : routes.ItemParameters;
		var path = (action.Collection ? routes.ClientList : routes.ClientItem) + $" + \"/{action.Name}\"";
		var body = upload ? "content" : action.Input is null ? "NoBody()" : "Body(input)";
		var taken = Arguments(
			parameters,
			upload ? "global::System.Net.Http.HttpContent content" : action.Input is null ? "" : $"{Discovery.Full(action.Input)} input",
			idempotent ? "string? idempotencyKey = null" : "",
			$"{Token} cancellation = default"
		);
		var send =
			$"(await Send(global::System.Net.Http.HttpMethod.Post, {path}, {body}, cancellation{(idempotent ? ", idempotencyKey: idempotencyKey" : "")}))!";
		if (Result(onto) is { } result)
			Method($"async {Task}<{result}> {method}({taken})", $"await Read<{result}>({send}, cancellation)");
		else
			_body.AppendLine($"\tpublic async {Task} {method}({taken})\n\t{{\n\t\tusing var response = {send};\n\t}}\n");
	}

	// what an action answers with, read off the Use that gave it its call; null when it answers with nothing that can be named
	private string? Result(List<InvocationExpressionSyntax> onto)
	{
		var use = onto.FirstOrDefault(c => Member(c) is "Use" or "UseAsync");
		if (use is null || compilation.GetSemanticModel(use.SyntaxTree).GetSymbolInfo(use).Symbol is not IMethodSymbol { TypeArguments.Length: 1 } call)
			return null;
		var type = call.TypeArguments[0];
		if (type is INamedTypeSymbol { Name: "Result" or "ApplyOutcome", TypeArguments.Length: 1 } outcome)
			type = outcome.TypeArguments[0];
		if (type.SpecialType is SpecialType.System_Boolean or SpecialType.System_Object || type.IsAnonymousType || type.TypeKind == TypeKind.TypeParameter)
			return null;
		return compilation.IsSymbolAccessibleWithin(type, compilation.Assembly)
			? Discovery.Full(type.WithNullableAnnotation(NullableAnnotation.NotAnnotated))
			: null;
	}

	private void Download((string Name, InvocationExpressionSyntax Call) download)
	{
		var method = Pascal(download.Name) + "Async";
		if (Onto(download.Call).Any(c => Member(c) == "Replace") || !_taken.Add(method))
			return;
		Method(
			$"{Task}<global::Nullean.Plumb.ClientFile?> {method}({Arguments(routes.ItemParameters, $"{Token} cancellation = default")})",
			$"File({routes.ClientItem} + \"/{download.Name}\", cancellation)"
		);
	}
}
