using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Nullean.Plumb.Html;
using Nullean.Plumb.Proxy;

namespace Nullean.Plumb.Tests;

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Widget))]
[JsonSerializable(typeof(Folio))]
[JsonSerializable(typeof(IReadOnlyList<Folio>))]
[JsonSerializable(typeof(Prefs))]
[JsonSerializable(typeof(IReadOnlyList<Prefs>))]
[JsonSerializable(typeof(Hit))]
[JsonSerializable(typeof(IReadOnlyList<Hit>))]
[JsonSerializable(typeof(Issue))]
[JsonSerializable(typeof(IReadOnlyList<Issue>))]
[JsonSerializable(typeof(Entry))]
[JsonSerializable(typeof(IReadOnlyList<Entry>))]
[JsonSerializable(typeof(Bill))]
[JsonSerializable(typeof(IReadOnlyList<Bill>))]
[JsonSerializable(typeof(Nullean.Plumb.Auth.ApiKeyInfo))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Auth.ApiKeyInfo>))]
[JsonSerializable(typeof(Nullean.Plumb.Html.StoredFile))]
[JsonSerializable(typeof(Snapshot))]
[JsonSerializable(typeof(IReadOnlyList<Snapshot>))]
[JsonSerializable(typeof(Passport))]
[JsonSerializable(typeof(IReadOnlyList<Passport>))]
[JsonSerializable(typeof(Flake))]
[JsonSerializable(typeof(Shard))]
[JsonSerializable(typeof(IReadOnlyList<Shard>))]
[JsonSerializable(typeof(Trinket))]
[JsonSerializable(typeof(IReadOnlyList<Trinket>))]
[JsonSerializable(typeof(Strongbox))]
[JsonSerializable(typeof(IReadOnlyList<Strongbox>))]
[JsonSerializable(typeof(Crate))]
[JsonSerializable(typeof(IReadOnlyList<Crate>))]
[JsonSerializable(typeof(Pallet))]
[JsonSerializable(typeof(IReadOnlyList<Pallet>))]
[JsonSerializable(typeof(Sprocket))]
[JsonSerializable(typeof(IReadOnlyList<Sprocket>))]
[JsonSerializable(typeof(Mechanism))]
[JsonSerializable(typeof(IReadOnlyList<Mechanism>))]
[JsonSerializable(typeof(Gadget))]
[JsonSerializable(typeof(IReadOnlyList<Gadget>))]
[JsonSerializable(typeof(Booking))]
[JsonSerializable(typeof(IReadOnlyList<Booking>))]
[JsonSerializable(typeof(Stone))]
[JsonSerializable(typeof(IReadOnlyList<Stone>))]
[JsonSerializable(typeof(Parchment))]
[JsonSerializable(typeof(IReadOnlyList<Parchment>))]
[JsonSerializable(typeof(Article))]
[JsonSerializable(typeof(IReadOnlyList<Article>))]
[JsonSerializable(typeof(Profile))]
[JsonSerializable(typeof(IReadOnlyList<Profile>))]
[JsonSerializable(typeof(Tick))]
[JsonSerializable(typeof(Hush))]
[JsonSerializable(typeof(Phrase))]
[JsonSerializable(typeof(IReadOnlyList<Tick>))]
[JsonSerializable(typeof(IReadOnlyList<Hush>))]
[JsonSerializable(typeof(IReadOnlyList<Phrase>))]
#if NET11_0_OR_GREATER
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Wallet>))]
[JsonSerializable(typeof(Wallet))]
#endif
[JsonSerializable(typeof(Nullean.Plumb.Tests.Feed))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Asset>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Blog>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Diary>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Draft>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Drawing>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Feed>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Gizmo>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Hatch>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Locker>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Meeting>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Memo>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Order>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Parcel>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Payment>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Person>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Reading>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Reply>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Signup>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Streamed>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Tag>))]
[JsonSerializable(typeof(IReadOnlyList<Nullean.Plumb.Tests.Trickled>))]
[JsonSerializable(typeof(Draft))]
[JsonSerializable(typeof(Retitle))]
[JsonSerializable(typeof(Account))]
[JsonSerializable(typeof(IReadOnlyList<Account>))]
[JsonSerializable(typeof(Signup))]
[JsonSerializable(typeof(Meeting))]
#if NET11_0_OR_GREATER
#endif
[JsonSerializable(typeof(Drawing))]
[JsonSerializable(typeof(BasketLine))]
[JsonSerializable(typeof(IReadOnlyList<BasketLine>))]
[JsonSerializable(typeof(Locker))]
[JsonSerializable(typeof(Reply))]
[JsonSerializable(typeof(Payment))]
[JsonSerializable(typeof(Ticket))]
[JsonSerializable(typeof(IReadOnlyList<Ticket>))]
[JsonSerializable(typeof(Comment))]
[JsonSerializable(typeof(Fixtures.Views.Leaflets.Leaflet))]
[JsonSerializable(typeof(IReadOnlyList<Fixtures.Views.Leaflets.Leaflet>))]
[JsonSerializable(typeof(Tag))]
[JsonSerializable(typeof(Person))]
[JsonSerializable(typeof(Gizmo))]
[JsonSerializable(typeof(Order))]
[JsonSerializable(typeof(Book))]
[JsonSerializable(typeof(IReadOnlyList<Book>))]
[JsonSerializable(typeof(Reading))]
[JsonSerializable(typeof(Memo))]
[JsonSerializable(typeof(Dossier))]
[JsonSerializable(typeof(IReadOnlyList<Dossier>))]
[JsonSerializable(typeof(ExportRequest))]
[JsonSerializable(typeof(Welcome))]
[JsonSerializable(typeof(Parcel))]
[JsonSerializable(typeof(Pebble))]
[JsonSerializable(typeof(Rack))]
[JsonSerializable(typeof(IReadOnlyList<Rack>))]
[JsonSerializable(typeof(RackBook))]
[JsonSerializable(typeof(IReadOnlyList<RackBook>))]
[JsonSerializable(typeof(Cellar))]
[JsonSerializable(typeof(IReadOnlyList<Cellar>))]
[JsonSerializable(typeof(Hatch))]
[JsonSerializable(typeof(Lounge))]
[JsonSerializable(typeof(IReadOnlyList<Lounge>))]
[JsonSerializable(typeof(IReadOnlyList<Pebble>))]
[JsonSerializable(typeof(Asset))]
[JsonSerializable(typeof(IReadOnlyList<Widget>))]
[JsonSerializable(typeof(Diary))]
[JsonSerializable(typeof(Blog))]
[JsonSerializable(typeof(Note))]
[JsonSerializable(typeof(Caller))]
[JsonSerializable(typeof(Buffered))]
[JsonSerializable(typeof(Waited))]
[JsonSerializable(typeof(Streamed))]
[JsonSerializable(typeof(Trickled))]
[JsonSerializable(typeof(IReadOnlyList<Buffered>))]
[JsonSerializable(typeof(IReadOnlyList<Caller>))]
[JsonSerializable(typeof(IReadOnlyList<Waited>))]
internal sealed partial class TestJson : JsonSerializerContext;

/// <summary>The modules of this assembly on a test server, as JSON, HTML or both.</summary>
public sealed partial class Host(WebApplication app) : IAsyncDisposable
{
	public HttpClient Client { get; } = app.GetTestClient();

	public FolioStore Folios => app.Services.GetRequiredService<FolioStore>();

	public PrefsStore Prefs => app.Services.GetRequiredService<PrefsStore>();

	public PersonalStore Personal => app.Services.GetRequiredService<PersonalStore>();

	public ArticleStore Articles => app.Services.GetRequiredService<ArticleStore>();

	public TickerStore Tickers => app.Services.GetRequiredService<TickerStore>();

	public WidgetService Widgets => app.Services.GetRequiredService<WidgetService>();

	public ChangeFeeds Changes => app.Services.GetRequiredService<ChangeFeeds>();

	public TicketStore Tickets => app.Services.GetRequiredService<TicketStore>();

	public PaymentStore Payments => app.Services.GetRequiredService<PaymentStore>();

	public MemoryIdempotency Idempotency => (MemoryIdempotency)app.Services.GetRequiredService<IIdempotencyStore>();

	public BasketStore Baskets => app.Services.GetRequiredService<BasketStore>();

	public DrawingStore Drawings => app.Services.GetRequiredService<DrawingStore>();

#if NET11_0_OR_GREATER
	public WalletStore Wallets => app.Services.GetRequiredService<WalletStore>();
#endif

	public OrderStore Orders => app.Services.GetRequiredService<OrderStore>();

	public MeetingStore Meetings => app.Services.GetRequiredService<MeetingStore>();

	public AccountStore Accounts => app.Services.GetRequiredService<AccountStore>();

	public DraftStore Drafts => app.Services.GetRequiredService<DraftStore>();

	public BookStore Books => app.Services.GetRequiredService<BookStore>();

	public PebbleStore Pebbles => app.Services.GetRequiredService<PebbleStore>();

	public MemoStore Memos => app.Services.GetRequiredService<MemoStore>();

	public ParcelStore Parcels => app.Services.GetRequiredService<ParcelStore>();

	public DiaryStore Diaries => app.Services.GetRequiredService<DiaryStore>();

	public AssetStore Assets => app.Services.GetRequiredService<AssetStore>();
	public CrateStore Crates => app.Services.GetRequiredService<CrateStore>();

	/// <summary>The pages and layouts HTML renders, for a test that puts a .cshtml of its own in.</summary>
	public HtmlViews Views => app.Services.GetRequiredService<HtmlViews>();

	/// <summary>Everything the modules of this assembly take, for a test that builds its own app.</summary>
	public static void Services(WebApplicationBuilder builder, string upstream = "http://127.0.0.1:1", bool idempotency = true)
	{
		builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolver = TestJson.Default);
		builder.Services.AddSingleton<WidgetService>();
		builder.Services.AddSingleton<TickerStore>();
		builder.Services.AddSingleton<ArticleStore>();
		builder.Services.AddSingleton<ParchmentStore>();
		builder.Services.AddSingleton(new MemoryStore<Stone, int>(p => p.Id, (p, id) => p with { Id = id }).Seed(new Stone { Id = 7, Name = "Seven" }));
		builder.Services.AddSingleton<BookingStore>();
		builder.Services.AddSingleton<MechanismStore>();
		builder.Services.AddSingleton<SprocketStore>();
		builder.Services.AddSingleton<CrateStore>();
		builder.Services.AddSingleton<PalletStore>();
		builder.Services.AddSingleton(Shards.NewStore());
		builder.Services.AddSingleton(new MemoryStore<Snapshot, int>(p => p.Id, (p, id) => p with { Id = id }));
		builder.Services.AddSingleton(new MemoryStore<Passport, int>(p => p.Id, (p, id) => p with { Id = id }));
		builder.Services.AddSingleton(new MemoryStore<Trinket, int>(t => t.Id, (t, id) => t with { Id = id }));
		builder.Services.AddSingleton(new MemoryStore<Strongbox, int>(t => t.Id, (t, id) => t with { Id = id }));
		builder.Services.AddSingleton<BrokenStore>();
		builder.Services.AddSingleton<PersonalStore>();
		builder.Services.AddSingleton<IssueStore>();
		builder.Services.AddSingleton<HitStore>();
		builder.Services.AddSingleton<PrefsStore>();
		builder.Services.AddSingleton<FolioStore>();
		builder.Services.AddSingleton<ProfileStore>();
		builder.Services.AddSingleton<OrderStore>();
		builder.Services.AddSingleton<MeetingStore>();
		builder.Services.AddSingleton<SignupStore>();
		builder.Services.AddSingleton<AccountStore>();
		builder.Services.AddSingleton<DraftStore>();
#if NET11_0_OR_GREATER
		builder.Services.AddSingleton<WalletStore>();
#endif
		builder.Services.AddSingleton<DrawingStore>();
		builder.Services.AddSingleton<BasketStore>();
		builder.Services.AddSingleton<LockerStore>();
		builder.Services.AddSingleton<ReplyStore>();
		builder.Services.AddSingleton<PaymentStore>();
		if (idempotency)
			builder.Services.AddSingleton<IIdempotencyStore, MemoryIdempotency>();
		builder.Services.AddSingleton<TicketStore>();
		builder.Services.AddSingleton<BookStore>();
		builder.Services.AddSingleton<PebbleStore>();
		builder.Services.AddSingleton<RackStore>();
		builder.Services.AddSingleton<MemoStore>();
		builder.Services.AddSingleton<ParcelStore>();
		builder.Services.AddSingleton<AssetStore>();
		builder.Services.AddSingleton<CallerStore>();
		builder.Services.AddSingleton<DiaryStore>();
		builder.Services.AddSingleton<IAuthorizationHandler, AuthorOnlyHandler>();
		builder.Services.AddForwarding();
		builder.Services.AddSingleton(new Upstream { Url = upstream });
		builder.Services.AddAuthentication("header").AddScheme<AuthenticationSchemeOptions, HeaderSignIn>("header", null);
		builder.Services.AddAuthorization(o => o.AddPolicy(DiariesModule.Policy, p => p.AddRequirements(new AuthorOnly())));
	}

	public static async Task<Host> Start(
		bool json = true,
		bool html = true,
		string prefix = "",
		string upstream = "http://127.0.0.1:1",
		string? also = null,
		IHeadContent? head = null,
		bool idempotency = true,
		bool validate = false,
		bool htmx = false,
		bool infinite = false,
		bool styles = true,
		string? pathBase = null,
		Action<WebApplicationBuilder>? configure = null,
		bool compress = false
	)
	{
		var builder = WebApplication.CreateBuilder();
		configure?.Invoke(builder);
		builder.WebHost.UseTestServer();
		Services(builder, upstream, idempotency);
		builder.Services.AddOpenApi();
		var modules = builder.Services.AddModules();
		if (json)
			_ = modules.AddJson();
		if (html)
		{
			_ = modules.AddHtml();
			// a request that sends no X-Zone is in no time zone the app knows of
			_ = modules.WithTimeZone(context => context.Request.Headers["X-Zone"] is [{ Length: > 0 } id, ..] ? TimeZoneInfo.FindSystemTimeZoneById(id) : null);
		}
		if (validate)
			_ = modules.AddValidateRoutes();
		if (compress)
			_ = modules.AddCompression();
		if (htmx)
			_ = modules.EnhanceWithHtmx(o => o.InfiniteScroll = infinite);
		if (!styles)
			_ = modules.WithoutDefaultStyles();
		if (head is not null)
			builder.Services.AddSingleton(head);
		var app = builder.Build();
		if (pathBase is not null)
			_ = app.UsePathBase(pathBase);
		app.UseAuthentication();
		app.UseAuthorization();
		app.UseOutputCache();
		app.MapModules(prefix).Traced("all");
		if (also is not null)
			_ = app.MapModules(also);
		_ = app.MapOpenApi();
		_ = app.MapPersonalData();
		_ = app.MapLlmsTxt("Plumb tests", "Every module of the test host.");
		await app.StartAsync();
		return new Host(app);
	}

	public async Task<HttpResponseMessage> Send(
		HttpMethod method,
		string path,
		string? accept = "application/json",
		string? body = null,
		string type = "application/json"
	)
	{
		using var request = new HttpRequestMessage(method, path);
		if (accept is not null)
			request.Headers.Accept.ParseAdd(accept);
		if (body is not null)
			request.Content = new StringContent(body, MediaTypeHeaderValue.Parse(type));
		return await Client.SendAsync(request);
	}

	/// <summary>Reads a form page as a browser would, then posts it with the token and cookie it was given.</summary>
	public Task<HttpResponseMessage> Post(string path, string from, params (string Name, string Value)[] fields) => Post(path, from, [], fields);

	/// <summary>The same with headers of htmx's.</summary>
	public async Task<HttpResponseMessage> Post(string path, string from, Dictionary<string, string> headers, params (string Name, string Value)[] fields)
	{
		using var page = await Client.GetAsync(from);
		var cookie = page.Headers.GetValues("Set-Cookie").First().Split(';')[0];
		var token = Token().Match(await page.Content.ReadAsStringAsync()).Groups[1].Value;
		using var request = new HttpRequestMessage(HttpMethod.Post, path)
		{
			Content = new FormUrlEncodedContent([
				new("__RequestVerificationToken", token),
				.. fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value))
			])
		};
		request.Headers.Add("Cookie", cookie);
		foreach (var (name, value) in headers)
			request.Headers.Add(name, value);
		return await Client.SendAsync(request);
	}

	[GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
	private static partial Regex Token();

	public async ValueTask DisposeAsync() => await app.DisposeAsync();
}
