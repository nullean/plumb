using Jot.Services;

var builder = WebApplication.CreateSlimBuilder(args);

// the store takes an id source, and what a singleton takes has to be a singleton too
builder.Services.AddSingleton<IIdSource, RandomIdSource>();
builder.Services.AddSingleton<INoteStore, InMemoryNoteStore>();
builder.Services.AddModules().AddHtml();

var app = builder.Build();

app.MapModules();

app.Run();

namespace Jot.Split.Web
{
	/// <summary>So tests can start this host.</summary>
	public sealed class SplitWebMarker;
}
