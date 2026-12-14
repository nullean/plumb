using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Nullean.Plumb.Tests;

/// <summary>
/// An identity provider that says yes: discovery, keys, a token with a signed id_token and the user's claims. The same endpoints stand in for
/// GitHub. Written without reflection, so it also runs in a native binary.
/// </summary>
public sealed class FakeProvider : IDisposable
{
	private readonly RSA _key = RSA.Create(2048);

	/// <summary>What the next id_token answers, from the challenge the app sent.</summary>
	public string Nonce { get; set; } = "";

	/// <summary>Extra JSON members of the id_token, such as <c>,"roles":["admin"]</c>.</summary>
	public string Claims { get; set; } = ",\"preferred_username\":\"ada@example.test\",\"roles\":[\"editor\"]";

	public string? AuthorizationSeen { get; private set; }

	public void Map(IEndpointRouteBuilder app, string issuer)
	{
		_ = app.MapGet(
			"/.well-known/openid-configuration",
			context => Json(
				context,
				$$"""
			{"issuer":"{{issuer}}","authorization_endpoint":"{{issuer}}/authorize","token_endpoint":"{{issuer}}/token",
			 "userinfo_endpoint":"{{issuer}}/userinfo","jwks_uri":"{{issuer}}/keys",
			 "response_types_supported":["code"],"subject_types_supported":["public"],"id_token_signing_alg_values_supported":["RS256"]}
			"""
			)
		);
		_ = app.MapGet("/keys", context =>
		{
			var key = _key.ExportParameters(false);
			return Json(
				context,
				$$"""{"keys":[{"kty":"RSA","use":"sig","kid":"k1","alg":"RS256","n":"{{Url(key.Modulus!)}}","e":"{{Url(key.Exponent!)}}"}]}"""
			);
		});
		_ = app.MapPost(
			"/token",
			context => Json(context, $$"""{"access_token":"an-access-token","token_type":"Bearer","expires_in":3600,"id_token":"{{Token(issuer)}}"}""")
		);
		_ = app.MapGet("/userinfo", context => Json(context, """{"sub":"42"}"""));
		_ = app.MapGet("/user", context =>
		{
			AuthorizationSeen = context.Request.Headers.Authorization;
			return Json(context, """{"id":7,"login":"octo","name":null,"email":null}""");
		});
	}

	private string Token(string issuer)
	{
		var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		var head = Url("""{"alg":"RS256","kid":"k1","typ":"JWT"}"""u8);
		var body = Url(
			Encoding.UTF8.GetBytes($$"""{"iss":"{{issuer}}","aud":"plumb","sub":"42","nonce":"{{Nonce}}","iat":{{now}},"exp":{{now + 600}}{{Claims}}}""")
		);
		var signature = _key.SignData(Encoding.ASCII.GetBytes($"{head}.{body}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
		return $"{head}.{body}.{Url(signature)}";
	}

	private static string Url(ReadOnlySpan<byte> bytes) => Base64Url.EncodeToString(bytes);

	private static Task Json(HttpContext context, string body)
	{
		context.Response.ContentType = "application/json";
		return context.Response.WriteAsync(body);
	}

	public void Dispose() => _key.Dispose();
}
