using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Nullean.Plumb.Auth;

// what the options of a provider need, said with the setting and where to give it; checked as the host starts
internal static class StartupChecks
{
	public static void GitHub(OAuthOptions o)
	{
		var failures = new List<string>();
		Required(failures, o.ClientId, "ClientId", "auth.GitHub(o => o.ClientId = ...)", "GitHub:ClientId");
		Required(failures, o.ClientSecret, "ClientSecret", "auth.GitHub(o => o.ClientSecret = ...)", "GitHub:ClientSecret");
		Throw<OAuthOptions>("github", failures);
	}

	public static void OpenIdConnect(string scheme, OpenIdConnectOptions o)
	{
		var failures = new List<string>();
		if (string.IsNullOrEmpty(o.Authority) && string.IsNullOrEmpty(o.MetadataAddress) && o.Configuration is null && o.ConfigurationManager is null)
		{
			failures.Add(
				$"The Authority of '{scheme}' is not set. Give auth.OpenIdConnect(\"{scheme}\", ...) o.Authority, the issuer's URL " +
					"(for example from configuration)."
			);
		}
		Required(failures, o.ClientId, "ClientId", $"auth.OpenIdConnect(\"{scheme}\", ...) o.ClientId", null);
		Throw<OpenIdConnectOptions>(scheme, failures);
	}

	private static void Required(List<string> failures, string? value, string setting, string where, string? key)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			failures.Add(
				$"{setting} is not set. Set it in {where}" +
					(key is null ? "." : $", for example from configuration ({key}). An unset configuration value reads as nothing.")
			);
		}
	}

	private static void Throw<TOptions>(string scheme, List<string> failures)
	{
		if (failures.Count > 0)
			throw new OptionsValidationException(scheme, typeof(TOptions), failures);
	}
}

internal sealed class ApiKeyOptionsValidator(IServiceProviderIsService services) : IValidateOptions<ApiKeyOptions>
{
	public ValidateOptionsResult Validate(string? name, ApiKeyOptions options)
	{
		if (name != ApiKeyDefaults.Scheme)
			return ValidateOptionsResult.Skip;

		var failures = new List<string>();
		if (string.IsNullOrWhiteSpace(options.Header))
			failures.Add("Header is empty. Set it in auth.ApiKey(o => o.Header = ...), or leave it at X-Api-Key.");
		// a key and a store: either is enough, and with neither no caller could ever sign in with one
		if (options.Keys.Count == 0 && !services.IsService(typeof(IApiKeyStore)))
		{
			failures.Add(
				"No API key can be found: Keys is empty and no IApiKeyStore is registered. Add keys in auth.ApiKey(o => o.Keys.Add(new ApiKey(key, name))), " +
					"or register a store with AddSingleton<IApiKeyStore, YourStore>()."
			);
		}
		if (options.Keys.Any(k => string.IsNullOrEmpty(k.Key)))
			failures.Add("A key in Keys is empty. An unset configuration value reads as nothing: give each ApiKey the key itself.");
		if (options.Keys.Any(k => string.IsNullOrWhiteSpace(k.Name)))
			failures.Add("A key in Keys has no Name. The name is who a request with the key is.");
		return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
	}
}
