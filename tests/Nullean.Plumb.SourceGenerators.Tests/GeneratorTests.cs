using AwesomeAssertions;
using Microsoft.CodeAnalysis;

namespace Nullean.Plumb.SourceGenerators.Tests;

public class GeneratorTests
{
	private const string App =
		"""
		namespace App.Features.BlogEntry
		{
			public sealed record BlogEntry
			{
				public int Id { get; init; }
				public string Title { get; init; } = "";
			}

			public sealed record Rename
			{
				public string Title { get; init; } = "";
			}

			public interface IStore;
			public sealed class Store : IStore;
			public sealed class Entries(IStore store)
			{
				public IStore Store { get; } = store;
				public IReadOnlyList<BlogEntry> All() => [];
				public BlogEntry? Find(int id) => null;
				public BlogEntry? Replace(int id, BlogEntry entry) => entry;
				public void Purge() { }
				public BlogEntry? Rename(int id, string title) => null;
			}

			public sealed class BlogEntryModule : Module<BlogEntry, int, Entries>
			{
				protected override void Configure(ModuleBuilder<BlogEntry, int, Entries> f)
				{
					f.List.Use(s => s.All());
					f.Show.Use((s, id) => s.Find(id));
					f.Update.Use((s, id, entry) => s.Replace(id, entry));
					f.Action<Rename>("rename-now").Use((s, id, input) => s.Rename(id, input.Title));
					f.CollectionAction("purge").Use(s => s.Purge());
				}
			}
		}
		""";

	// a module over an entity and a Configure body, for the diagnostics
	private static string Module(string entity, string configure = "", string name = "Thing") =>
		$$"""
		{{entity}}
		public sealed class {{name}}Service;
		public sealed class {{name}}Module : Module<{{name}}, int, {{name}}Service>
		{
			protected override void Configure(ModuleBuilder<{{name}}, int, {{name}}Service> f)
			{
				{{configure}}
			}
		}
		""";

	private const string Thing = "public sealed record Thing { public int Id { get; init; } public string Name { get; init; } = \"\"; }";

	[Test]
	public async Task A_module_gets_typed_routes_registrations_and_views_that_compile()
	{
		var run = Host.Generate(App);

		run.Diagnostics.Should().BeEmpty();
		run.Errors.Should().BeEmpty();
		run
			.Generated
			.Should()
			.Contain("class BlogEntryRoutes")
			.And
			.Contain("\"/blog-entries\"")
			.And
			.Contain("public static string RenameNow(int id) => Show(id) + \"/rename-now\";")
			.And
			.Contain("public static string Purge() => List() + \"/purge\";")
			.And
			.Contain("TryAddScoped<global::App.Features.BlogEntry.Entries>")
			.And
			.Contain("TryAddScoped<global::App.Features.BlogEntry.IStore, global::App.Features.BlogEntry.Store>")
			.And
			.Contain("MapModules(")
			.And
			.Contain("AddHtml(")
			.And
			.Contain("EntityView<global::App.Features.BlogEntry.Rename>");
		await Task.CompletedTask;
	}

	// the generator writes the typed routes and the runtime maps them: two copies of one rule, which must agree
	[Test]
	[Arguments("Note", "/notes")]
	[Arguments("Category", "/categories")]
	[Arguments("Key", "/keys")]
	[Arguments("Status", "/statuses")]
	[Arguments("Box", "/boxes")]
	[Arguments("Match", "/matches")]
	[Arguments("Dish", "/dishes")]
	[Arguments("OrderLine", "/order-lines")]
	[Arguments("Person", "/people")]
	[Arguments("Child", "/children")]
	[Arguments("TeamMember", "/team-members")]
	[Arguments("ProjectPerson", "/project-people")]
	[Arguments("Series", "/series")]
	[Arguments("Criterion", "/criteria")]
	public async Task The_typed_routes_name_an_entity_as_the_runtime_maps_it(string entity, string pattern)
	{
		var run = Host.Generate(Module($"public sealed record {entity} {{ public int Id {{ get; init; }} }}", name: entity));
		var mapped = (string)typeof(IModule).Assembly.GetType("Nullean.Plumb.ModuleNames")!.GetMethod("Pattern")!.Invoke(null, [entity])!;

		mapped.Should().Be(pattern);
		run.Generated.Should().Contain($"\"{pattern}\"");
		await Task.CompletedTask;
	}

	[Test]
	[Arguments("/app/BlogEntry/ShowPages.cshtml", "PLMB019")]
	[Arguments("/app/BlogEntry/FormPge.cshtml", "PLMB019")]
	[Arguments("/app/BlogEntry/ShwoPage.cshtml", "PLMB019")]
	[Arguments("/app/BlogEntry/showpage.cshtml", "PLMB019")]
	[Arguments("/app/BlogEntries/ShowPage.cshtml", "PLMB020")]
	[Arguments("/app/BlogEntri/ListPage.cshtml", "PLMB020")]
	public async Task A_page_typo_is_a_build_error(string path, string id)
	{
		var run = Host.Generate(App, [path]);

		run.Ids.Should().Contain(id);
		await Task.CompletedTask;
	}

	[Test]
	[Arguments("/app/BlogEntry/ShowPage.cshtml")]
	[Arguments("/app/BlogEntry/_ShowPages.cshtml")]
	[Arguments("/app/BlogEntry/Archive.cshtml")]
	[Arguments("/app/BlogEntry/LastWeek.cshtml")]
	[Arguments("/app/Shared/Banner.cshtml")]
	[Arguments("/app/Elsewhere/ShowPage.cshtml")]
	public async Task A_page_that_is_right_or_unrelated_is_not_a_typo(string path)
	{
		var run = Host.Generate(App, [path]);

		run.Ids.Should().NotContain(["PLMB019", "PLMB020"]);
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_layout_in_a_modules_folder_is_that_modules_alone()
	{
		var run = Host.Generate(App, ["/app/BlogEntry/Layout.cshtml", "/app/Common/Layout.cshtml"]);

		run.Errors.Should().BeEmpty();
		run
			.Generated
			.Should()
			.Contain(
				"views.AddLayout(typeof(global::App.Features.BlogEntry.BlogEntryModule), static (page, _) => new(global::App.BlogEntry.Layout.Create(page)));"
			)
			.And
			.Contain("views.Layout = static (page, _) => new(global::App.Common.Layout.Create(page));");
		await Task.CompletedTask;
	}

	private const string Composed =
		"""

		namespace App.Features.BlogEntry
		{
			using System.Threading.Tasks;
			using Microsoft.AspNetCore.Http;
			using Nullean.Plumb.Html;

			public sealed record AppView<TModel>(TModel Page);

			public sealed class AppComposer<TModel> : IViewComposer<TModel, AppView<TModel>>
			{
				public ValueTask<AppView<TModel>> Compose(TModel model, HttpContext context) => new(new AppView<TModel>(model));
			}
		}
		""";

	private static string Composer(string name, string contract, string view) =>
		$$"""

		namespace App.Features.BlogEntry
		{
			public sealed class {{name}} : Nullean.Plumb.Html.{{contract}}
			{
				public System.Threading.Tasks.ValueTask<{{view}}> Compose(
					{{(contract.StartsWith("ILayout", StringComparison.Ordinal) ? "Nullean.Plumb.Html.Page" : "Nullean.Plumb.Html.ShowModel<BlogEntry>")}} model,
					Microsoft.AspNetCore.Http.HttpContext context
				) => default;
			}
		}
		""";

	private const string Show = "IViewComposer<Nullean.Plumb.Html.ShowModel<BlogEntry>, string>";

	[Test]
	public async Task A_pages_own_composer_wins_and_the_generic_one_is_closed_for_the_rest()
	{
		var run = Host.Generate(
			App + Composed + Composer("ShowComposer", Show, "string"),
			["/app/BlogEntry/ShowPage.cshtml", "/app/BlogEntry/FormPage.cshtml"]
		);

		run.Diagnostics.Should().BeEmpty();
		run.Errors.Should().BeEmpty();
		run
			.Generated
			.Should()
			.Contain("TryAddScoped<global::App.Features.BlogEntry.ShowComposer>")
			.And
			.Contain("TryAddScoped<global::App.Features.BlogEntry.AppComposer<global::Nullean.Plumb.Html.FormModel<global::App.Features.BlogEntry.BlogEntry>>>")
			.And
			.NotContain("AppComposer<global::Nullean.Plumb.Html.ShowModel");
		await Task.CompletedTask;
	}

	[Test]
	public async Task Layout_composers_are_called_for_the_layout_they_name()
	{
		var run = Host.Generate(
			App + Composer("ShellComposer", "ILayoutComposer<string>", "string") + Composer("SectionComposer", "ILayoutComposer<BlogEntryModule, int>", "int"),
			["/app/BlogEntry/Layout.cshtml", "/app/Common/Layout.cshtml"]
		);

		run.Diagnostics.Should().BeEmpty();
		run.Errors.Should().BeEmpty();
		run
			.Generated
			.Should()
			.Contain("GetRequiredService<global::App.Features.BlogEntry.ShellComposer>(context.RequestServices)).Compose(page, context)")
			.And
			.Contain("GetRequiredService<global::App.Features.BlogEntry.SectionComposer>(context.RequestServices)).Compose(page, context)")
			.And
			.Contain("TryAddScoped<global::App.Features.BlogEntry.ShellComposer>");
		await Task.CompletedTask;
	}

	[Test]
	[Arguments(Show, "string")]
	[Arguments("ILayoutComposer<string>", "string")]
	[Arguments("ILayoutComposer<BlogEntryModule, string>", "string")]
	public async Task Two_composers_for_one_model_are_PLMB010(string contract, string view)
	{
		var run = Host.Generate(
			App + Composer("First", contract, view) + Composer("Second", contract, view),
			["/app/BlogEntry/ShowPage.cshtml", "/app/BlogEntry/Layout.cshtml", "/app/Common/Layout.cshtml"]
		);

		run.Ids.Should().Equal("PLMB010");
		await Task.CompletedTask;
	}

	[Test]
	[Arguments(Show, "string")]
	[Arguments("ILayoutComposer<string>", "string")]
	[Arguments("ILayoutComposer<BlogEntryModule, string>", "string")]
	public async Task A_composer_nothing_calls_is_PLMB011(string contract, string view)
	{
		var run = Host.Generate(App + Composer("Lonely", contract, view));

		run.Ids.Should().Equal("PLMB011");
		await Task.CompletedTask;
	}

	[Test]
	public async Task The_apps_error_page_is_used_and_a_librarys_is_not()
	{
		var run = Host.Generate(App, ["/app/Common/ErrorPage.cshtml", "/app/Features/BlogEntry/ErrorPage.cshtml"]);

		run
			.Generated
			.Should()
			.Contain("views.ErrorPage = static (model, _) => new(new global::Nullean.Plumb.Html.PageView(global::App.Common.ErrorPage.Create(model), model));")
			.And
			.NotContain("TryAddErrorPage")
			.And
			.NotContain("ErrorPage|");
		await Task.CompletedTask;
	}

	// these tests compile a library, which is what writes a registration for the app
	[Test]
	public async Task A_library_with_pages_writes_a_registration_for_them()
	{
		var run = Host.Generate(App, ["/app/BlogEntry/ShowPage.cshtml", "/app/BlogEntry/Layout.cshtml", "/app/Common/Layout.cshtml"]);

		run.Diagnostics.Should().BeEmpty();
		run.Errors.Should().BeEmpty();
		run
			.Generated
			.Should()
			.Contain(
				"[assembly: global::Nullean.Plumb.Html.PlumbViewsAttribute(typeof(global::Nullean.Plumb.Generated.AppPlumbViews), " +
					"\"Layout|global::App.Features.BlogEntry.BlogEntryModule\", \"ShowPage|global::App.Features.BlogEntry.BlogEntry\")]"
			)
			.And
			.Contain("views.TryAddShowPage<global::App.Features.BlogEntry.BlogEntry>(")
			.And
			.Contain("views.TryAddLayout(typeof(global::App.Features.BlogEntry.BlogEntryModule)")
			// only the app's own Common/Layout counts
			.And
			.NotContain("views.TryAddLayout(typeof(global::App.Common");
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_library_with_nothing_to_show_writes_no_registration()
	{
		Host.Generate(App).Generated.Should().NotContain("PlumbViewsAttribute");
		await Task.CompletedTask;
	}

	private static MetadataReference Pages(string assembly, string page) =>
		Host.Library(
			$$"""
			[assembly: Nullean.Plumb.Html.PlumbViewsAttribute(typeof({{assembly}}.Views), "{{page}}")]
			namespace {{assembly}}
			{
				public static class Views
				{
					public static void AddServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
					public static void AddViews(Nullean.Plumb.Html.HtmlViews views) { }
				}
			}
			""",
			assembly
		);

	[Test]
	public async Task An_app_adds_what_the_libraries_it_references_have()
	{
		var run = Host.Generate(App, null, Pages("One", "ShowPage|global::Some.Thing"), Pages("Two", "ListPage|global::Some.Thing"));

		run.Diagnostics.Should().BeEmpty();
		run.Errors.Should().BeEmpty();
		run
			.Generated
			.Should()
			.Contain("global::One.Views.AddServices(builder.Services);")
			.And
			.Contain("global::One.Views.AddViews(views);")
			.And
			.Contain("global::Two.Views.AddViews(views);");
		await Task.CompletedTask;
	}

	[Test]
	public async Task Two_libraries_with_one_page_are_PLMB012_unless_the_app_has_its_own()
	{
		const string page = "ShowPage|global::App.Features.BlogEntry.BlogEntry";
		MetadataReference[] libraries = [Pages("One", page), Pages("Two", page)];

		Host.Generate(App, null, libraries).Ids.Should().Equal("PLMB012");
		Host.Generate(App, ["/app/BlogEntry/ShowPage.cshtml"], libraries).Ids.Should().BeEmpty();
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_dependency_with_two_implementations_is_left_to_the_app()
	{
		var run = Host.Generate(App.Replace("public sealed class Store : IStore;", "public sealed class Store : IStore; public sealed class Other : IStore;"));

		run.Errors.Should().BeEmpty();
		run.Generated.Should().NotContain("IStore, global::");
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_module_in_a_referenced_library_is_mapped_and_given_views_by_the_host()
	{
		var library = Host.Library(App);

		var run = Host.Generate("public static class Nothing;", extra: library);

		run.Errors.Should().BeEmpty();
		run
			.Generated
			.Should()
			.Contain("new global::App.Features.BlogEntry.BlogEntryModule()")
			.And
			.Contain("EntityView<global::App.Features.BlogEntry.BlogEntry>")
			.And
			.Contain("EntityView<global::App.Features.BlogEntry.Rename>");
		await Task.CompletedTask;
	}

	[Test]
	public async Task Pages_beside_a_module_and_the_apps_layout_are_used()
	{
		var run = Host.Generate(
			App,
			[
				"/app/Features/BlogEntry/ShowPage.cshtml",
				"/app/Common/Layout.cshtml",
				"/app/Features/Other/ListPage.cshtml",
				"/elsewhere/Features/BlogEntry/FormPage.cshtml"
			]
		);

		run
			.Generated
			.Should()
			.Contain(
				"ShowPage = static (model, _) => new(new global::Nullean.Plumb.Html.PageView(global::App.Features.BlogEntry.ShowPage.Create(model), model))"
			)
			.And
			.Contain("views.Layout = static (page, _) => new(global::App.Common.Layout.Create(page))")
			// another slice's folder, and a file outside the project, are not this module's
			.And
			.NotContain("ListPage =")
			.And
			.NotContain("FormPage =");
		await Task.CompletedTask;
	}

	[Test]
	[Arguments("public sealed class Thing { public int Id { get; set; } }")]
	[Arguments("public sealed record Thing { public string Id { get; init; } = \"\"; }")]
	[Arguments("public sealed record Thing { public int Id { get; } }")]
	public async Task An_entity_without_a_settable_id_on_a_record_is_PLMB001(string entity)
	{
		var run = Host.Generate(Module(entity));

		run.Ids.Should().Contain("PLMB001");
		await Task.CompletedTask;
	}

	[Test]
	public async Task Update_without_Show_is_PLMB002()
	{
		var run = Host.Generate(Module(Thing, "f.Update.Use((s, id, thing) => thing);"));

		run.Ids.Should().Equal("PLMB002");
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_query_record_that_cannot_be_built_is_PLMB008()
	{
		var run = Host.Generate(
			Module("public sealed record Thing { public int Id { get; init; } }\npublic sealed record Search(string Q);", "f.List.Query<Search>();")
		);

		run.Ids.Should().Equal("PLMB008");
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_property_a_query_cannot_fill_is_PLMB009_and_the_rest_is_read()
	{
		var run = Host.Generate(
			Module(
				"public sealed record Thing { public int Id { get; init; } }\npublic sealed record Search { public string? Q { get; init; } public Thing? Other { get; init; } }",
				"f.List.Query<Search>();"
			)
		);

		run.Ids.Should().Equal("PLMB009");
		run.Errors.Should().BeEmpty();
		run.Generated.Should().Contain("reader.OptionalText(\"Q\"");
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_record_that_contains_itself_is_left_off_the_form_one_level_down()
	{
		var run = Host.Generate(
			Module(
				"public sealed record Node { public string Name { get; init; } = \"\"; public List<Node> Children { get; init; } = []; }\n" +
					"public sealed record Thing { public int Id { get; init; } public Node Root { get; init; } = new(); }"
			)
		);

		run.Ids.Should().Equal("PLMB003");
		run.Errors.Should().BeEmpty();
		run.Generated.Should().Contain("\"Root\"").And.NotContain("\"Children\"");
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_property_a_form_cannot_edit_is_PLMB003_and_left_off()
	{
		var run = Host.Generate(
			Module("public sealed record Thing { public int Id { get; init; } public Dictionary<string, string> Tags { get; init; } = []; }")
		);

		run.Ids.Should().Equal("PLMB003");
		run.Errors.Should().BeEmpty();
		run.Generated.Should().NotContain("\"Tags\"");
		await Task.CompletedTask;
	}

	private static string WithService(string service) => Module(Thing).Replace("public sealed class ThingService;", service);

	[Test]
	public async Task A_service_marked_Singleton_is_registered_as_one()
	{
		var run = Host.Generate(WithService("[PlumbService(PlumbLifetime.Singleton)] public sealed class ThingService { }"));

		run.Generated.Should().Contain("TryAddSingleton<global::ThingService>");
		run.Ids.Should().BeEmpty();
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_service_marked_External_is_left_to_the_app()
	{
		var run = Host.Generate(WithService("[PlumbService(PlumbLifetime.External)] public sealed class ThingService { }"));

		run.Generated.Should().NotContain("ThingService>(services)");
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_scoped_service_holding_a_collection_is_PLMB018()
	{
		var run = Host.Generate(WithService("public sealed class ThingService { private readonly List<Thing> _all = []; }"));

		run.Ids.Should().Equal("PLMB018");
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_service_that_says_what_it_is_does_not_warn_about_its_state()
	{
		var run = Host.Generate(
			WithService("[PlumbService(PlumbLifetime.Singleton)] public sealed class ThingService { private readonly List<Thing> _all = []; }")
		);

		run.Ids.Should().BeEmpty();
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_service_the_app_registers_itself_is_not_warned_about()
	{
		var run = Host.Generate(
			WithService("public sealed class ThingService { private readonly List<Thing> _all = []; }") +
				"\npublic static class Startup { public static void Run(Microsoft.Extensions.DependencyInjection.IServiceCollection s) => Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddSingleton<ThingService>(s); }"
		);

		run.Ids.Should().BeEmpty();
		await Task.CompletedTask;
	}

	[Test]
	public async Task An_interface_with_two_implementations_is_PLMB017()
	{
		var run = Host.Generate(
			Module(Thing).Replace("public sealed class ThingService;", "public sealed class ThingService(IClock clock) { }") +
				"\npublic interface IClock { }\npublic sealed class A : IClock { }\npublic sealed class B : IClock { }"
		);

		run.Ids.Should().Equal("PLMB017");
		await Task.CompletedTask;
	}

	[Test]
	public async Task An_interface_marked_External_is_not_PLMB017()
	{
		var run = Host.Generate(
			Module(Thing).Replace("public sealed class ThingService;", "public sealed class ThingService(IClock clock) { }") +
				"\n[PlumbService(PlumbLifetime.External)] public interface IClock { }"
		);

		run.Ids.Should().BeEmpty();
		await Task.CompletedTask;
	}

	[Test]
	[Arguments("f.Action(\"archive\").Use((s, id) => { }); f.Action(\"archive\").Use((s, id) => { });")]
	[Arguments("f.Action(\"archive\").Use((s, id) => { }); f.Upload(\"archive\");")]
	[Arguments("f.CollectionAction(\"purge\").Use(s => { }); f.CollectionAction(\"purge\").Use(s => { });")]
	public async Task An_action_declared_twice_is_PLMB015(string configure)
	{
		var run = Host.Generate(Module(Thing, configure));

		run.Ids.Should().Equal("PLMB015");
		await Task.CompletedTask;
	}

	[Test]
	[Arguments("f.Action(\"archive\").Use((s, id) => { }); f.CollectionAction(\"archive\").Use(s => { });")]
	[Arguments("f.Action(\"archive\").Use((s, id) => { }); f.Download(\"archive\");")]
	public async Task Actions_on_different_routes_may_share_a_name(string configure)
	{
		var run = Host.Generate(Module(Thing, configure));

		run.Ids.Should().NotContain("PLMB015");
		await Task.CompletedTask;
	}

	[Test]
	public async Task An_operation_given_a_body_twice_is_PLMB016()
	{
		var run = Host.Generate(Module(Thing, "f.List.Use(s => []); f.List.Use(s => []);"));

		run.Ids.Should().Equal("PLMB016");
		await Task.CompletedTask;
	}

	[Test]
	public async Task An_operation_configured_apart_from_its_body_is_not_a_duplicate()
	{
		var run = Host.Generate(Module(Thing, "f.Show.Use((s, id) => null); f.Show.Deprecated(System.DateTimeOffset.MaxValue);"));

		run.Ids.Should().NotContain("PLMB016");
		await Task.CompletedTask;
	}

	[Test]
	[Arguments("f.Show.Use(async (s, id) => await System.Threading.Tasks.Task.FromResult<Thing?>(null));")]
	[Arguments("f.CollectionAction(\"purge\").Use(s => System.Threading.Tasks.Task.CompletedTask);")]
	public async Task A_task_passed_to_Use_names_UseAsync(string configure)
	{
		var run = Host.Generate(Module(Thing, configure));

		run.Errors.Should().ContainSingle().Which.GetMessage().Should().Contain("UseAsync");
		await Task.CompletedTask;
	}

	[Test]
	[Arguments("f.Action(\"Archive Now\").Use((s, id) => { });")]
	[Arguments("var name = System.Environment.MachineName; f.Action(name).Use((s, id) => { });")]
	public async Task An_action_name_that_is_not_a_plain_literal_is_PLMB004(string configure)
	{
		var run = Host.Generate(Module(Thing, configure));

		run.Ids.Should().Equal("PLMB004");
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_type_missing_from_the_JSON_context_is_PLMB005_once_the_app_answers_JSON()
	{
		const string json =
			"""

			[System.Text.Json.Serialization.JsonSerializable(typeof(Thing))]
			public sealed partial class Context : System.Text.Json.Serialization.JsonSerializerContext
			{
				public Context() : base(null) { }
				protected override System.Text.Json.JsonSerializerOptions? GeneratedSerializerOptions => null;
				public override System.Text.Json.Serialization.Metadata.JsonTypeInfo? GetTypeInfo(Type type) => null;
			}
			""";

		var withoutJson = Host.Generate(Module(Thing) + json);
		var withJson = Host.Generate(Module(Thing) + json + "\npublic static class Startup { public static void Run(PlumbBuilder b) => b.AddJson(); }");

		withoutJson.Ids.Should().BeEmpty();
		var missing = withJson.Diagnostics.Should().ContainSingle(d => d.Id == "PLMB005").Which;
		missing.GetMessage(null).Should().Contain("IReadOnlyList<Thing>");
		// an error, which carries every missing type for the quick fix
		missing.Severity.Should().Be(DiagnosticSeverity.Error);
		missing.Properties["types"].Should().Be("System.Collections.Generic.IReadOnlyList<Thing>");
		await Task.CompletedTask;
	}

	[Test]
	public async Task Two_modules_over_one_entity_name_are_PLMB006()
	{
		var run = Host.Generate(
			Module(Thing) +
				"""

			public sealed class SecondModule : Module<Thing, int, ThingService>
			{
				protected override void Configure(ModuleBuilder<Thing, int, ThingService> f) { }
			}
			"""
		);

		run.Ids.Should().Equal("PLMB006");
		await Task.CompletedTask;
	}

	[Test]
	[Arguments("public sealed record Thing(string Name) { public int Id { get; init; } }")]
	[Arguments("public sealed record Thing { public int Id { get; init; } public required string Name { get; init; } }")]
	public async Task A_type_a_form_cannot_start_from_is_PLMB007(string entity)
	{
		var run = Host.Generate(Module(entity));

		run.Ids.Should().Equal("PLMB007");
		await Task.CompletedTask;
	}

	[Test]
	public async Task An_action_input_that_is_not_a_record_is_PLMB007()
	{
		var run = Host.Generate(
			Module(Thing + " public sealed class Note { public string Text { get; set; } = \"\"; }", "f.Action<Note>(\"note\").Use((s, id, note) => { });")
		);

		run.Ids.Should().Equal("PLMB007");
		run.Errors.Should().BeEmpty();
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_state_machines_actions_get_typed_routes_named_after_their_triggers()
	{
		var run = Host.Generate(
			Module(
				Thing +
					" public enum Move { SendBack, sign_off } public static class Flow { public static Nullean.Entities.StateMachine<int, Move> Machine = null!; }",
				"""
			var flow = f.Machine(Flow.Machine, thing => thing.Id);
			flow.Action(Move.SendBack).Use((s, id) => { });
			flow.Action(Move.sign_off).Use((s, id) => { });
			"""
			)
		);

		run.Diagnostics.Should().BeEmpty();
		run.Errors.Should().BeEmpty();
		run.Generated.Should().Contain("SendBack(int id) => Show(id) + \"/send-back\";").And.Contain("SignOff(int id) => Show(id) + \"/sign-off\";");
	}

	[Test]
	public async Task A_trigger_the_generator_cannot_read_is_reported()
	{
		var run = Host.Generate(
			Module(
				Thing +
					" public enum Move { Go } public static class Flow { public static Nullean.Entities.StateMachine<int, Move> Machine = null!; public static Move Next; }",
				"f.Machine(Flow.Machine, thing => thing.Id).Action(Flow.Next).Use((s, id) => { });"
			)
		);

		run.Ids.Should().Equal("PLMB004");
	}

	[Test]
	public async Task A_key_that_routes_cannot_carry_is_reported()
	{
		var run = Host.Generate(
			"""
			public sealed record Key(int Number, object Other);
			public sealed record Thing { public Key Id { get; init; } = null!; }
			public sealed class Things;
			public sealed class ThingModule : Module<Thing, Key, Things>
			{
				protected override void Configure(ModuleBuilder<Thing, Key, Things> f) { }
			}
			"""
		);

		run.Ids.Should().Equal("PLMB010");
	}

	[Test]
	public async Task A_client_is_written_only_for_a_module_that_asks()
	{
		var marked = Module(Thing, "f.Show.Use((s, id) => null); f.List.Replace(routes => { });").Replace(
			"public sealed class ThingModule",
			"[GenerateClient] public sealed class ThingModule",
			StringComparison.Ordinal
		);
		var asked = Host.Generate(marked);

		asked.Errors.Should().BeEmpty();
		asked.Generated.Should().Contain("class ThingClient").And.Contain("ShowAsync(int id").And.NotContain("ListAsync").And.NotContain("CreateAsync");
		Host.Generate(Module(Thing, "f.Show.Use((s, id) => null);")).Generated.Should().NotContain("ThingClient");
	}

	[Test]
	[Arguments("public sealed record Odd(int Size) : Part;")]
	[Arguments("public sealed record Odd : Part { public System.Collections.Generic.List<Part> Parts { get; init; } = []; }")]
	public async Task A_list_with_a_type_no_form_can_build_is_left_off_it(string odd)
	{
		var run = Host.Generate(
			Module(
				"[System.Text.Json.Serialization.JsonDerivedType(typeof(Odd))] public abstract record Part; " + odd +
					" public sealed record Thing { public int Id { get; init; } public System.Collections.Generic.List<Part> Parts { get; init; } = []; }"
			),
			[]
		);

		run.Ids.Should().Contain("PLMB003");
		run.Errors.Should().BeEmpty();
	}

	private const string Choices =
		"public enum Plan { Free, Team }\n[System.Flags] public enum Perk { None = 0, Email = 1, Phone = 2, Both = 3, Post = 4, Mail = 4 }\n";

	[Test]
	public async Task A_radio_hint_on_an_enum_describes_a_radio_group_read_as_a_choice_that_compiles()
	{
		var run = Host.Generate(
			Module(
				Choices +
					"public sealed record Thing { public int Id { get; init; } [System.ComponentModel.DataAnnotations.UIHint(\"radio\")] public Plan Plan { get; init; } }"
			)
		);

		run.Ids.Should().BeEmpty();
		run.Errors.Should().BeEmpty();
		run.Generated.Should().Contain("InputKind.Radio, false").And.Contain("reader.Choice<global::Plan>(\"Plan\", current.Plan)");
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_flags_enum_is_a_group_of_its_single_flags_read_as_flags_that_compiles()
	{
		var run = Host.Generate(
			Module(Choices + "public sealed record Thing { public int Id { get; init; } public Perk Perk { get; init; } public Perk? Extra { get; init; } }")
		);

		run.Ids.Should().BeEmpty();
		run.Errors.Should().BeEmpty();
		run.Generated.Should().Contain("InputKind.CheckboxGroup").And.Contain("reader.Flags<global::Perk>(\"Perk\", current.Perk)");
		run.Generated.Should().Contain("reader.OptionalFlags<global::Perk>(\"Extra\", current.Extra)");
		// neither the zero member nor a combination, and one of the two names of a value
		run.Generated.Should().Contain("Flagged<global::Perk>(x.Perk, global::Perk.Email, global::Perk.Phone, global::Perk.Post)");
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_list_of_strings_with_allowed_values_is_a_group_and_without_them_stays_rows()
	{
		var run = Host.Generate(
			Module(
				"public sealed record Thing { public int Id { get; init; } " +
					"[System.ComponentModel.DataAnnotations.AllowedValues(\"a\", \"b\")] public List<string> Picked { get; init; } = []; " +
					"public string[] Free { get; init; } = []; }"
			)
		);

		run.Ids.Should().BeEmpty();
		run.Errors.Should().BeEmpty();
		run.Generated.Should().Contain("reader.Selection(\"Picked\", new string[] { \"a\", \"b\" })").And.Contain("reader.Rows<string>(\"Free\"");
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_radio_hint_on_anything_but_an_enum_is_PLMB014_and_the_input_its_type_gets()
	{
		var run = Host.Generate(
			Module(
				"public sealed record Thing { public int Id { get; init; } [System.ComponentModel.DataAnnotations.UIHint(\"radio\")] public string Name { get; init; } = \"\"; }"
			)
		);

		run.Ids.Should().Equal("PLMB014");
		run.Errors.Should().BeEmpty();
		run.Generated.Should().Contain("InputKind.Text").And.NotContain("InputKind.Radio");
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_query_with_flags_and_allowed_values_describes_boxes_that_compile()
	{
		var run = Host.Generate(
			Module(
				Choices + "public sealed record Thing { public int Id { get; init; } }\n" +
					"public sealed record Search { public Perk Perk { get; init; } [System.ComponentModel.DataAnnotations.AllowedValues(\"a\", \"b\")] public string[] Tag { get; init; } = []; }",
				"f.List.Query<Search>();"
			)
		);

		run.Ids.Should().BeEmpty();
		run.Errors.Should().BeEmpty();
		run.Generated.Should().Contain("QueryParameter.Flags<global::Perk>(\"Perk\", \"Email\", \"Phone\", \"Post\")");
		run.Generated.Should().Contain("QueryParameter.Many(\"Tag\", \"a\", \"b\")").And.Contain("reader.Flags<global::Perk>(\"Perk\", current.Perk)");
		await Task.CompletedTask;
	}
	private static string Slice(string name, string attribute = "", string pattern = "") =>
		$$"""
		public sealed record {{name}} { public int Id { get; init; } }
		public sealed class {{name}}Service;
		{{attribute}}
		public sealed class {{name}}Module : Module<{{name}}, int, {{name}}Service>
		{
			{{pattern}}
			protected override void Configure(ModuleBuilder<{{name}}, int, {{name}}Service> f) => f.List.Use(_ => []);
		}
		""";

	[Test]
	public async Task A_module_is_registered_for_navigation_titled_after_its_entity_in_the_plural_unless_it_says_otherwise()
	{
		var run = Host.Generate(Slice("OrderLine") + Slice("Folder", "[Nav(\"Files\", Order = 3)]") + Slice("Vault", "[Nav(Hidden = true)]"));

		run.Diagnostics.Should().BeEmpty();
		run.Errors.Should().BeEmpty();
		run
			.Generated
			.Should()
			.Contain("new global::Nullean.Plumb.NavEntry(typeof(global::OrderLineModule), \"Order lines\", 0, false, null, null)")
			.And
			.Contain("new global::Nullean.Plumb.NavEntry(typeof(global::FolderModule), \"Files\", 3, false, null, null)")
			.And
			.Contain("new global::Nullean.Plumb.NavEntry(typeof(global::VaultModule), \"Vaults\", 0, true, null, null)");
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_Module_attribute_sets_the_route_the_typed_routes_use()
	{
		var run = Host.Generate(
			Module(Thing, name: "Thing").Replace("public sealed class ThingModule", "[Module(\"/things-and-stuff\")] public sealed class ThingModule")
		);

		run.Errors.Should().BeEmpty();
		run.Generated.Should().Contain("\"/things-and-stuff\"").And.NotContain("\"/things\"");
		await Task.CompletedTask;
	}

	[Test]
	public async Task A_module_whose_pattern_is_another_modules_then_a_parameter_names_that_module_as_its_parent()
	{
		var run = Host.Generate(
			Slice("Basket") + Slice("Line", pattern: "protected override string Pattern => \"/baskets/{basket}/lines\";") + Slice(
				"Orphan",
				pattern: "protected override string Pattern => \"/nowhere/{id}/orphans\";"
			)
		);

		run.Errors.Should().BeEmpty();
		run
			.Generated
			.Should()
			.Contain("typeof(global::LineModule), \"Lines\", 0, false, typeof(global::BasketModule), \"basket\")")
			.And
			.Contain("typeof(global::OrphanModule), \"Orphans\", 0, false, null, null)");
		await Task.CompletedTask;
	}
}
