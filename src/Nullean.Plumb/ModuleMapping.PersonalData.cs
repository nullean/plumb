using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Nullean.Plumb;

internal sealed partial class ModuleMapper<T, TId, TService>
{
	private void MapPersonalData()
	{
		if (_f.PersonalOwned is not { } owned)
			return;
		var anonymise = _f.PersonalAnonymise;
		var name = module.GetType().Name;
		services.GetRequiredService<PersonalDataSources>().Sources.Enqueue(new PersonalDataSource(name, Export, Erase));

		async Task<string> Export(HttpContext context)
		{
			var items = await owned(Service(context), Request(context)).ConfigureAwait(false);
			var options = context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
			// net10.0 has no GetTypeInfo<T>(), which the analyzer asks for on net11.0
#pragma warning disable CA2263
			var info = (JsonTypeInfo<IReadOnlyList<T>>)options.GetTypeInfo(typeof(IReadOnlyList<T>));
#pragma warning restore CA2263
			return JsonSerializer.Serialize(items, info);
		}

		async Task<PersonalDataReport> Erase(HttpContext context)
		{
			var request = Request(context);
			var service = Service(context);
			var set = context.RequestServices.GetService<ConstraintSet<T>>();
			var time = request.Time;
			var report = new PersonalDataReport();
			foreach (var item in await owned(service, request).ConfigureAwait(false))
			{
				var id = shape.Id(item);
				if (anonymise is not null && _f.Update.Call is { } update)
				{
					var changed = anonymise(item);
					if (set?.Validate(changed, time).Where(v => v.Severity == Severity.Error).Select(v => v.Message).ToArray() is { Length: > 0 } broken)
					{
						report.Failed.Add($"{Format(id)}: {string.Join(" ", broken)}");
						continue;
					}
					if (await Try(() => update(service, id, shape.WithId(changed, id), request), report, id).ConfigureAwait(false))
					{
						report.Anonymised++;
						await Publish(context, ChangeKind.Updated, Format(id), changed).ConfigureAwait(false);
					}
				}
				else if (_f.Delete.Call is { } delete)
				{
					if (await Try(() => delete(service, id, request), report, id).ConfigureAwait(false))
					{
						report.Deleted++;
						await Publish(context, ChangeKind.Deleted, Format(id), null).ConfigureAwait(false);
					}
				}
				else
					report.Failed.Add($"{Format(id)}: the module has neither Delete nor an update to anonymise with.");
			}
			return report;
		}
	}

	// a call that says no, by a result or by an exception, is a row that stays and is named; anything else is done
	private static async Task<bool> Try(Func<ValueTask<object?>> call, PersonalDataReport report, TId id)
	{
		try
		{
			switch (await call().ConfigureAwait(false))
			{
				case Result<T>.Fail fail:
					report.Failed.Add($"{Format(id)}: {string.Join(" ", fail.Violations.Select(v => v.Message))}");
					return false;
				case ApplyOutcome<T>.Failure failure:
					report.Failed.Add($"{Format(id)}: {string.Join(" ", failure.Violations.Select(v => v.Message))}");
					return false;
				case null or false:
					return false;
				default:
					return true;
			}
		}
		catch (ConstraintViolationException e)
		{
			report.Failed.Add($"{Format(id)}: {e.Message}");
			return false;
		}
	}
}
