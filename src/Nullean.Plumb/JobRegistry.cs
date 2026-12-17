using System.Text.Json;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace Nullean.Plumb;

/// <summary>A declared job, with the module it belongs to.</summary>
internal sealed class JobDefinition(Type moduleType, JobSpec spec)
{
	public Type ModuleType { get; } = moduleType;
	public string Module { get; } = Telemetry.ModuleClassName(moduleType);
	public JobSpec Spec { get; } = spec;
	public string Name => Spec.Name;
	public string Key => Module + "/" + Spec.Name;

	public JobInfo Info =>
		new(Module, Name, Spec.Kind, Spec.Cron, Spec.Zone, Spec.AllowOverlap, Spec.MaxAttempts, Spec.Backoff, Spec.Timeout, Spec.Concurrency);
}

/// <summary>
/// Every job the app's modules declare, read once when the app starts, and checked there: a job with a bad name, no code, a cron that cannot be read or
/// a type its JSON cannot carry stops the app with a message that names it, rather than failing on the first run.
/// </summary>
internal sealed class JobRegistry
{
	private readonly Dictionary<string, JobDefinition> _jobs = [];

	public JobRegistry(IEnumerable<ServiceModuleRegistration> registrations, IOptions<JsonOptions> json)
	{
		Json = json.Value.SerializerOptions;
		var problems = new List<string>();
		var modules = new Dictionary<string, Type>(StringComparer.Ordinal);
		foreach (var registration in registrations)
		{
			var definition = registration.Module.Describe();
			var module = Telemetry.ModuleClassName(definition.Module);
			if (modules.TryGetValue(module, out var other) && other != definition.Module)
			{
				problems.Add(
					$"{other.FullName} and {definition.Module.FullName} both are called '{module}': a run is recorded by the module's name, so two modules cannot share one."
				);
				continue;
			}
			modules[module] = definition.Module;
			foreach (var spec in definition.Jobs)
			{
				var job = new JobDefinition(definition.Module, spec);
				if (Check(job, problems) && !_jobs.TryAdd(job.Key, job))
					problems.Add($"{job.Key} is declared twice: a job's name is its identity in a module.");
			}
		}
		if (problems.Count > 0)
			throw new InvalidOperationException("The jobs declared by this app cannot start:" + string.Concat(problems.Select(p => "\n - " + p)));
	}

	public JsonSerializerOptions Json { get; }

	public IReadOnlyCollection<JobDefinition> All => _jobs.Values;

	public JobDefinition? Find(string module, string job) => _jobs.GetValueOrDefault(module + "/" + job);

	public JobDefinition? Find(Type module, string job) => Find(Telemetry.ModuleClassName(module), job);

	public JobDefinition Require(Type module, string job) =>
		Find(module, job) ??
			throw new InvalidOperationException(
				$"No job '{job}' is declared by {module.Name}. Is the module part of this app (AddModules(m => m.Add<...>()) lists the ones it exposes), and is it a Module<TService> that declares it?"
			);

	private bool Check(JobDefinition job, List<string> problems)
	{
		var before = problems.Count;
		var spec = job.Spec;
		var name = $"{job.Module}/{spec.Name}";
		if (!ValidName(spec.Name))
			problems.Add($"{name}: a job's name is lower-case words and dashes starting with a letter ('purge', 'export-file').");
		if (spec.Body is null)
			problems.Add($"{name} is declared and given no code: call Use or UseAsync on it.");
		if (spec.Kind == JobKind.Scheduled && (spec.Cron is not { } cron || cron.ToString().Length == 0))
			problems.Add($"{name} is a schedule without a cron expression.");
		foreach (var type in new[] { spec.Input, spec.Status, spec.Output }.OfType<Type>())
		{
			try
			{
				_ = Json.GetTypeInfo(type);
			}
			catch (Exception e) when (e is NotSupportedException or InvalidOperationException)
			{
				problems.Add(
					$"{name} uses {type.Name}, which the app's JSON options cannot read or write. Add [JsonSerializable(typeof({type.Name}))] to the JsonSerializerContext passed to AddJson()."
				);
			}
		}
		return problems.Count == before;
	}

	internal static bool ValidName(string name) =>
		name.Length > 0 && char.IsAsciiLetterLower(name[0]) && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-') &&
			!name.EndsWith('-') && !name.Contains("--", StringComparison.Ordinal);

	public string? Write(Type? type, object? value) => type is null || value is null ? null : JsonSerializer.Serialize(value, Json.GetTypeInfo(type));

	public object? Read(Type? type, string? json) => type is null || json is null ? null : JsonSerializer.Deserialize(json, Json.GetTypeInfo(type));
}
