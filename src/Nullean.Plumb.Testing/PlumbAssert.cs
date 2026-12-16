using System.Net;
using Microsoft.AspNetCore.Http;

namespace Nullean.Plumb.Testing;

/// <summary>Assertions on what a module refuses with. They throw <see cref="PlumbTestException"/>, so they work under any test framework.</summary>
public static class PlumbAssert
{
	/// <summary>Runs a call of a generated client and returns what it was refused with. Fails when the call went through, or was refused by another exception.</summary>
	public static async Task<ModuleClientException> RefusedAsync(Func<Task> call)
	{
		try
		{
			await call().ConfigureAwait(false);
		}
		catch (ModuleClientException refused)
		{
			return refused;
		}
		throw new PlumbTestException("Expected the call to be refused, but it went through.");
	}

	/// <summary>Fails unless the refusal has this status.</summary>
	public static ModuleClientException ShouldHaveStatus(this ModuleClientException refused, HttpStatusCode status)
	{
		if (refused.StatusCode != status)
			throw new PlumbTestException($"Expected the module to answer {(int)status}, but it answered {(int?)refused.StatusCode}: {refused.Message}");
		return refused;
	}

	/// <summary>Fails unless the refusal names a broken rule on <paramref name="field"/>, with <paramref name="message"/> when it is given.</summary>
	/// <remarks>The field is the name in the body, as JSON writes it: <c>name</c> for <c>Name</c>.</remarks>
	public static ModuleClientException ShouldHaveError(this ModuleClientException refused, string field, string? message = null)
	{
		HasError(refused.Errors, field, message);
		return refused;
	}

	/// <summary>Reads the problem details of an answer, and fails unless it has the status and the content type of one.</summary>
	public static async Task<HttpValidationProblemDetails> ReadProblemAsync(this HttpResponseMessage response, HttpStatusCode status)
	{
		if (response.StatusCode != status)
			throw new PlumbTestException($"Expected {(int)status}, but the app answered {(int)response.StatusCode}.");
		var type = response.Content.Headers.ContentType?.MediaType;
		if (type != "application/problem+json")
			throw new PlumbTestException($"Expected problem details (application/problem+json), but the app answered {type ?? "no content type"}.");
		var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
		return System.Text.Json.JsonSerializer.Deserialize(body, PlumbTestJson.Default.HttpValidationProblemDetails) ??
			throw new PlumbTestException("The problem details were empty.");
	}

	/// <summary>Fails unless the problem names a broken rule on <paramref name="field"/>, with <paramref name="message"/> when it is given.</summary>
	public static HttpValidationProblemDetails ShouldHaveError(this HttpValidationProblemDetails problem, string field, string? message = null)
	{
		HasError(new Dictionary<string, string[]>(problem.Errors), field, message);
		return problem;
	}

	internal static void HasError(IReadOnlyDictionary<string, string[]> errors, string field, string? message)
	{
		if (!errors.TryGetValue(field, out var found))
			throw new PlumbTestException($"Expected a message for '{field}', but there is none. Fields with messages: {Describe(errors)}");
		if (message is not null && !found.Contains(message))
			throw new PlumbTestException($"Expected '{message}' for '{field}', but it says: {string.Join(" | ", found)}");
	}

	private static string Describe(IReadOnlyDictionary<string, string[]> errors) =>
		errors.Count == 0 ? "none" : string.Join(", ", errors.Keys.Select(k => $"'{k}'"));
}
