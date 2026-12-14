using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Nullean.Plumb;

/// <summary>What <c>AddModules()</c> returns: the host says here how its modules are exposed.</summary>
public sealed class PlumbBuilder
{
	private readonly PlumbOptions _options;

	private PlumbBuilder(IServiceCollection services, PlumbOptions options)
	{
		Services = services;
		_options = options;
	}

	public IServiceCollection Services { get; }

	/// <summary>Called by the generated <c>AddModules()</c>.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	public static PlumbBuilder Create(IServiceCollection services)
	{
		var options = services.Select(d => d.ServiceType == typeof(PlumbOptions) ? d.ImplementationInstance as PlumbOptions : null).FirstOrDefault(
			o => o is not null
		);
		if (options is null)
		{
			options = new PlumbOptions();
			services.AddSingleton(options);
			services.AddSingleton<ModulePaths>();
			services.AddProblemDetails();
			// appended after the app's own configuration, so replacing the resolver does not lose the problem types
			services.PostConfigure<JsonOptions>(o => o.SerializerOptions.TypeInfoResolverChain.Add(PlumbJsonContext.Default));
		}
		return new PlumbBuilder(services, options);
	}

	/// <summary>Answers and reads <c>application/json</c>.</summary>
	public PlumbBuilder AddJson() => AddRepresentation<JsonRepresentation>();

	public PlumbBuilder AddRepresentation<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TRepresentation>() where TRepresentation : class, IRepresentation
	{
		Services.TryAddEnumerable(ServiceDescriptor.Singleton<IRepresentation, TRepresentation>());
		return this;
	}

	/// <summary>Conventions this host adds to one module, on top of what the module declares.</summary>
	public PlumbBuilder Group<TModule>(Action<RouteGroupBuilder> configure)
	{
		_options.Groups.Add((typeof(TModule), configure));
		return this;
	}
}

internal sealed class PlumbOptions
{
	public List<(Type Module, Action<RouteGroupBuilder> Configure)> Groups { get; } = [];
}
