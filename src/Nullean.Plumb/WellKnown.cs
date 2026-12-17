using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Nullean.Plumb;

/// <summary>What <c>/.well-known/security.txt</c> (RFC 9116) says: how to tell the site's owners about a vulnerability.</summary>
public sealed class SecurityTxtOptions
{
	private readonly List<string> _contacts = [];
	private readonly List<string> _policies = [];

	/// <summary>A way to reach whoever takes security reports: <c>mailto:</c>, <c>https:</c> or <c>tel:</c>. At least one.</summary>
	public SecurityTxtOptions Contact(string uri)
	{
		_contacts.Add(Uri(uri, "Contact"));
		return this;
	}

	/// <summary>Where the disclosure policy is written.</summary>
	public SecurityTxtOptions Policy(string uri)
	{
		_policies.Add(Uri(uri, "Policy"));
		return this;
	}

	/// <summary>After this the file is out of date and a reader should not trust it. Required, and in the future when the app starts.</summary>
	public DateTimeOffset? Expires { get; set; }

	/// <summary>The languages reports may be written in, as language tags: <c>en, nl</c>.</summary>
	public string? PreferredLanguages { get; set; }

	/// <summary>Where this file is, when it is not the address it was fetched from (<c>https://example.com/.well-known/security.txt</c>).</summary>
	public string? Canonical { get; set; }

	private static string Uri(string value, string field) =>
		value.Any(char.IsControl) || !System.Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("mailto" or "https" or "tel")
			? throw new ArgumentException($"{field} of security.txt is an https:, mailto: or tel: address, in one line: '{value}'.", nameof(value))
			: value;

	internal string Write(TimeProvider time)
	{
		if (_contacts.Count == 0)
			throw new InvalidOperationException("security.txt needs a Contact.");
		if (Expires is not { } expires || expires <= time.GetUtcNow())
			throw new InvalidOperationException("security.txt needs an Expires in the future: a file that has run out is worse than none.");
		if (PreferredLanguages?.Any(char.IsControl) == true || Canonical?.Any(char.IsControl) == true)
			throw new InvalidOperationException("security.txt values are one line each.");
		var text = new StringBuilder();
		foreach (var contact in _contacts)
			_ = text.Append("Contact: ").Append(contact).Append("\r\n");
		_ = text.Append("Expires: ").Append(expires.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)).Append("\r\n");
		if (PreferredLanguages is { Length: > 0 })
			_ = text.Append("Preferred-Languages: ").Append(PreferredLanguages).Append("\r\n");
		foreach (var policy in _policies)
			_ = text.Append("Policy: ").Append(policy).Append("\r\n");
		if (Canonical is { Length: > 0 })
			_ = text.Append("Canonical: ").Append(Canonical).Append("\r\n");
		return text.ToString();
	}
}

public static class WellKnownExtensions
{
	/// <summary>
	/// Serves <c>/.well-known/security.txt</c> (RFC 9116, as <c>text/plain; charset=utf-8</c>) from what <paramref name="configure"/> says. It
	/// throws here, at startup, when the file would be invalid: no <c>Contact</c>, or an <c>Expires</c> that is missing or already past.
	/// </summary>
	public static IEndpointConventionBuilder MapSecurityTxt(this IEndpointRouteBuilder app, Action<SecurityTxtOptions> configure)
	{
		var options = new SecurityTxtOptions();
		configure(options);
		var time = (TimeProvider?)app.ServiceProvider.GetService(typeof(TimeProvider)) ?? TimeProvider.System;
		var text = options.Write(time);
		return app.MapMethods("/.well-known/security.txt", [HttpMethods.Get], context =>
		{
			context.Response.ContentType = "text/plain; charset=utf-8";
			context.Response.Headers.CacheControl = "public, max-age=86400";
			return context.Response.WriteAsync(text, context.RequestAborted);
		}).ExcludeFromDescription();
	}

	/// <summary>
	/// <c>/.well-known/change-password</c> redirects to where the app's users change their password, so a password manager can send them
	/// there (the address it asks for is a standard). <paramref name="to"/> is a path of this app.
	/// </summary>
	public static IEndpointConventionBuilder MapChangePassword(this IEndpointRouteBuilder app, string to)
	{
		if (!to.StartsWith('/') || to.StartsWith("//", StringComparison.Ordinal) || to.Any(char.IsControl))
			throw new ArgumentException($"The change-password page is a path of this app, like /account/password: '{to}'.", nameof(to));
		return app.MapMethods("/.well-known/change-password", [HttpMethods.Get], context =>
		{
			context.Response.Redirect(context.Request.PathBase + to);
			return Task.CompletedTask;
		}).ExcludeFromDescription();
	}
}
