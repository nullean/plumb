using System.Text.Json;
using System.Text.Json.Serialization;
using Club.Web;
using Nullean.Plumb;
using Nullean.Plumb.Assets;
using Nullean.Plumb.Html;

var builder = WebApplication.CreateSlimBuilder(args);

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolver = AppJson.Default);
builder.Services.AddOpenApi();
// the members are in memory, so there is one store; everything else AddModules() registers
builder.Services.AddSingleton<MemberStore>();
// EnhanceWithHtmx is the one switch: live checks, rows and actions without a reload, search as you type, the next page on scroll.
// There is no Common/Layout.cshtml and no stylesheet, so the pages carry Plumb's default styles.
builder.Services.AddModules().AddJson().AddHtml().EnhanceWithHtmx(o => o.InfiniteScroll = true).AddAssets(a => a.Entry("src/main.ts"));

var app = builder.Build();

app.UseAssets();
app.MapModules();
app.MapOpenApi();
app.MapGet("/", () => Results.Redirect("/members"));

app.Run();

namespace Club.Web
{
	[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
	[JsonSerializable(typeof(Member))]
	[JsonSerializable(typeof(Paged<Member>))]
	[JsonSerializable(typeof(IReadOnlyList<Member>))]
	[JsonSerializable(typeof(SetPassword))]
	internal sealed partial class AppJson : JsonSerializerContext;

	/// <summary>So tests can start this host.</summary>
	public sealed class ClubMarker;
}
