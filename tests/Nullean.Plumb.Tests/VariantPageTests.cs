using AwesomeAssertions;
using Nullean.Plumb.Html;

namespace Nullean.Plumb.Tests;

/// <summary>A form page written by hand, the way a .cshtml would.</summary>
public sealed class DrawingPage : Slice<FormModel<Drawing>>
{
	public override Task ExecuteAsync()
	{
		using var f = BeginForm(Model.Form);
		foreach (var row in f.Variants(d => d.Shapes))
		{
			WriteLiteral($"<section data-type=\"{row.Type}\">");
			if (row.As<Circle>() is { } circle)
				WriteHtml(circle.Input(c => c.Radius, "How round"));
			if (row.As<Label>() is { } label)
				WriteHtml(label.TextArea(l => l.Text));
			WriteHtml(row.TypeSelect());
			WriteHtml(row.Remove("Away"));
			WriteLiteral("</section>");
		}
		WriteHtml(f.AddRow(d => d.Shapes));
		WriteHtml(f.AddVariant(d => d.Shapes, "circle", "One more circle"));
		return Task.CompletedTask;
	}
}

public class VariantPageTests
{
	[Test]
	public async Task A_page_of_your_own_lays_each_type_out_and_posts_the_same_form()
	{
		await using var host = await Host.Start();
		host.Views.Add(host.Views.Find<Drawing>()! with
		{
			FormPage = (model, _) => ValueTask.FromResult(new PageView(new DrawingPage { Model = model }, model))
		});

		using var page = await host.Send(HttpMethod.Get, "/drawings/1/edit", "text/html");
		var form = await page.Content.ReadAsStringAsync();

		var circle = form.Split("<section ")[1];
		var label = form.Split("<section ")[2];
		circle
			.Should()
			.StartWith("data-type=\"circle\"")
			.And
			.Contain("How round")
			.And
			.Contain("name=\"Shapes[0].Radius\"")
			.And
			.Contain("name=\"Shapes[0]._type\"")
			.And
			.Contain("value=\"remove:Shapes:0\"")
			.And
			.NotContain("Shapes[0].Text");
		label.Should().Contain("<textarea id=\"shapes-1-text\"");
		form
			.Should()
			.Contain("name=\"Shapes[0]._kind\" value=\"circle\"")
			.And
			.Contain("name=\"Shapes.Index\" value=\"1\"")
			.And
			.Contain("value=\"add:Shapes:divider\"")
			.And
			.Contain(">One more circle</button>");
	}
}
