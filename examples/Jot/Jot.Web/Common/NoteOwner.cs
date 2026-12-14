using System.Security.Claims;
using Jot.Domain;
using Microsoft.AspNetCore.Authorization;
using Nullean.Plumb.Auth;

namespace Jot.Web.Common;

/// <summary>Who may change a note: the one who wrote it, or anyone when nobody did.</summary>
public static class NoteOwner
{
	public const string Policy = "note-owner";

	public static string? Id(ClaimsPrincipal user) => user.FindFirst(SignInClaims.Subject)?.Value;

	// the note itself is the resource a policy is asked about
	public static void Add(AuthorizationOptions options) =>
		options.AddPolicy(Policy, p => p.RequireAssertion(c => c.Resource is Note note && note.MayBeChangedBy(Id(c.User))));
}
