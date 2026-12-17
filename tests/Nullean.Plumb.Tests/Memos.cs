using System.ComponentModel.DataAnnotations;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Nullean.Entities;

namespace Nullean.Plumb.Tests;

public sealed record Memo
{
	public int Id { get; init; }
	public string Text { get; init; } = "";
	public bool Locked { get; init; }
	public bool Pinned { get; init; }

	[Editable(false)]
	public int Version { get; init; } = 1;
}

public sealed class MemoStore
{
	public Memo? Stored { get; set; } = new() { Id = 1, Text = "Draft" };

	/// <summary>Someone else writes between plumb's check and ours.</summary>
	public bool Race { get; set; }

	public int Published { get; private set; }

	public Memo? Find(int id) => id == 1 ? Stored : null;

	// compare and write in one step: the only place a lost update can really be stopped
	public Result<Memo> Replace(Memo next, string? expected)
	{
		if (Race)
			Stored = Stored! with { Version = Stored.Version + 1 };
		if (expected != $"{Stored!.Version}")
			return new Result<Memo>.Fail(next, [new Violation("Someone else changed this memo.") { ConstraintId = "conflict" }]);
		return new Result<Memo>.Ok(Stored = next with { Version = Stored.Version + 1 });
	}

	public Result<Memo>? Remove(int id)
	{
		if (Find(id) is not { } memo)
			return null;
		if (memo.Pinned)
			return new Result<Memo>.Fail(memo, [Violation.Error("pinned", "A pinned memo stays.")]);
		Stored = null;
		return new Result<Memo>.Ok(memo);
	}

	public void Publish() => Published++;
}

[GenerateClient]
public sealed class MemosModule : Module<Memo, int, MemoStore>
{
	protected override void Configure(ModuleBuilder<Memo, int, MemoStore> f)
	{
		f.Version(m => m.Version);
		f.Show.CacheControl("private, max-age=60").Use((s, id) => s.Find(id));
		f.Events.Changes();
		f.Update.When(m => !m.Locked).UseResult((s, _, memo, request) => s.Replace(memo, request.ExpectedVersion));
		f.Delete.UseResult((s, id) => s.Remove(id));
		f.Action("publish").When(m => !m.Locked).Use((s, _) => s.Publish());
		f
			.Action("purge")
			.Use((_, _) =>
			{ })
			.Endpoint(e => e.RequireAuthorization());
	}
}

/// <summary>Signs in whoever the X-User header names.</summary>
public sealed class HeaderSignIn(
	IOptionsMonitor<AuthenticationSchemeOptions> options,
	ILoggerFactory logger,
	UrlEncoder encoder
) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
	protected override Task<AuthenticateResult> HandleAuthenticateAsync()
	{
		if (Request.Headers["X-User"].ToString() is not { Length: > 0 } name)
			return Task.FromResult(AuthenticateResult.NoResult());
		var identity = new System.Security.Claims.ClaimsIdentity([new(System.Security.Claims.ClaimTypes.Name, name)], Scheme.Name);
		return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new(identity), Scheme.Name)));
	}
}
