using System.Net;
using AwesomeAssertions;

namespace Nullean.Plumb.Tests;

public class VariantFormTests
{
	// what the edit page of the stored drawing would post untouched
	private static (string, string)[] AsShown =>
		[
			("Name", "Logo"),
			("Shapes.Index", ""),
			("Shapes.Index", "0"),
			("Shapes[0]._kind", "circle"),
			("Shapes[0]._type", "circle"),
			("Shapes[0].Colour", "red"),
			("Shapes[0].Radius", "3"),
			("Shapes.Index", "1"),
			("Shapes[1]._kind", "label"),
			("Shapes[1]._type", "label"),
			("Shapes[1].Colour", "black"),
			("Shapes[1].Text", "Hi"),
		];

	private static Task<HttpResponseMessage> Save(Host host, IEnumerable<(string, string)> fields) => host.Post("/drawings/1", "/drawings/1/edit", [.. fields]);

	private static (string, string)[] With(string name, string value) => [.. AsShown.Where(f => f.Item1 != name), (name, value)];

	private static async Task<string> Text(Task<HttpResponseMessage> sending)
	{
		using var response = await sending;
		return await response.Content.ReadAsStringAsync();
	}

	[Test]
	public async Task Each_row_has_the_fields_of_its_type_and_there_is_a_button_to_add_each()
	{
		await using var host = await Host.Start();

		var form = await Text(host.Send(HttpMethod.Get, "/drawings/1/edit", "text/html"));

		form
			.Should()
			.Contain("name=\"Shapes[0].Radius\" aria-invalid=\"false\"")
			.And
			.Contain("name=\"Shapes[1].Text\"")
			.And
			.NotContain("name=\"Shapes[1].Radius\"")
			.And
			.Contain("<option value=\"circle\" selected>Circle</option>")
			.And
			.Contain("value=\"add:Shapes:circle\"")
			.And
			.Contain("value=\"add:Shapes:label\"")
			.And
			.Contain("value=\"add:Shapes:divider\"");
	}

	[Test]
	public async Task An_edit_keeps_each_rows_type_and_what_the_form_does_not_show()
	{
		await using var host = await Host.Start();

		using var response = await Save(host, With("Shapes[0].Radius", "5"));

		response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host
			.Drawings
			.Stored
			.Shapes
			.Should()
			.Equal(new Circle { Radius = 5, Colour = "red", Source = new Uri("https://example.test/c") }, new Label { Text = "Hi" });
	}

	[Test]
	public async Task Choosing_another_type_replaces_the_row_and_keeps_what_they_share()
	{
		await using var host = await Host.Start();

		var shown = await Text(Save(host, [.. With("Shapes[0]._type", "label"), ("_row", "type:Shapes:0")]));
		using var saved = await Save(host, With("Shapes[0]._type", "label"));

		shown.Should().Contain("name=\"Shapes[0].Text\"").And.NotContain("name=\"Shapes[0].Radius\"");
		host.Drawings.Stored.Shapes[0].Should().Be(new Label { Colour = "red" });
	}

	[Test]
	[Arguments("circle", "Shapes[n2].Radius")]
	[Arguments("label", "Shapes[n2].Text")]
	public async Task A_row_is_added_of_the_type_asked_for(string type, string field)
	{
		await using var host = await Host.Start();

		var form = await Text(Save(host, [.. AsShown, ("_row", $"add:Shapes:{type}")]));

		form.Should().Contain($"name=\"{field}\"").And.Contain($"name=\"Shapes[n2]._kind\" value=\"{type}\"");
		host.Drawings.Stored.Shapes.Should().HaveCount(2);
	}

	[Test]
	public async Task A_new_row_is_saved_as_its_type_and_one_left_blank_is_dropped()
	{
		await using var host = await Host.Start();

		using var response = await Save(
			host,
			[
				.. AsShown,
				("Shapes.Index", "n2"),
				("Shapes[n2]._kind", "label"),
				("Shapes[n2]._type", "label"),
				("Shapes[n2].Text", "New"),
				("Shapes.Index", "n3"),
				("Shapes[n3]._kind", "label"),
				("Shapes[n3]._type", "label"),
				("Shapes[n3].Text", ""),
				("Shapes[n3].Colour", ""),
				("Shapes.Index", "n4"),
				("Shapes[n4]._kind", "divider"),
				("Shapes[n4]._type", "divider"),
				("Shapes[n4].Colour", "black"),
			]
		);

		response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
		host.Drawings.Stored.Shapes.Skip(2).Should().Equal(new Label { Text = "New", Colour = "black" }, new Divider { Colour = "black" });
	}

	[Test]
	public async Task A_removed_row_leaves_the_others_as_they_were()
	{
		await using var host = await Host.Start();

		var form = await Text(Save(host, [.. AsShown, ("_row", "remove:Shapes:0")]));
		using var saved = await Save(host, AsShown.Where(f => !f.Item1.StartsWith("Shapes[0]", StringComparison.Ordinal) && f != ("Shapes.Index", "0")));

		form.Should().Contain("name=\"Shapes[1].Text\"").And.NotContain("name=\"Shapes[0].Radius\"");
		host.Drawings.Stored.Shapes.Should().Equal(new Label { Text = "Hi" });
	}

	[Test]
	public async Task A_type_the_list_does_not_have_is_refused()
	{
		await using var host = await Host.Start();

		using var response = await Save(host, With("Shapes[0]._type", "stray"));

		response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
		(await response.Content.ReadAsStringAsync()).Should().Contain("That is not a type of this list.");
		host.Drawings.Stored.Shapes.Should().HaveCount(2);
	}

	[Test]
	public async Task A_value_of_a_type_no_one_named_is_kept_and_can_only_be_removed()
	{
		await using var host = await Host.Start();
		host.Drawings.Stored = host.Drawings.Stored with { Shapes = [new Stray { Colour = "blue" }] };

		var form = await Text(host.Send(HttpMethod.Get, "/drawings/1/edit", "text/html"));
		using var saved = await Save(host, [("Name", "Renamed"), ("Shapes.Index", ""), ("Shapes.Index", "0")]);

		form.Should().Contain("value=\"remove:Shapes:0\"").And.NotContain("Shapes[0]._type");
		(host.Drawings.Stored.Name, host.Drawings.Stored.Shapes.Single()).Should().Be(("Renamed", new Stray { Colour = "blue" }));
	}

	[Test]
	public async Task The_item_page_says_what_each_row_is()
	{
		await using var host = await Host.Start();

		var page = await Text(host.Send(HttpMethod.Get, "/drawings/1", "text/html"));

		page.Should().Contain("Circle: red, 3").And.Contain("Label: black, Hi");
	}
}
