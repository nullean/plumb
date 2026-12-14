using System.Reflection;
using Microsoft.AspNetCore.Http.Metadata;

namespace Nullean.Plumb;

internal sealed class IdDescription(ParameterInfo parameter) : IParameterBindingMetadata
{
	public string Name => "id";
	public bool HasTryParse => true;
	public bool HasBindAsync => false;
	public ParameterInfo ParameterInfo => parameter;
	public bool IsOptional => false;
}

internal sealed class ResponseDescription(Type? type, int status) : IProducesResponseTypeMetadata
{
	public Type? Type => type ?? typeof(void);
	public int StatusCode => status;
	public IEnumerable<string> ContentTypes => type is null ? [] : ["application/json"];
}

// Described as a bound parameter, never as IAcceptsMetadata: routing enforces that one, and would answer a form post (or any
// other content type) with a bare 415 before the handler could read it or say why not
internal sealed class BodyDescription(ParameterInfo parameter) : IParameterBindingMetadata
{
	public string Name => "body";
	public bool HasTryParse => false;
	public bool HasBindAsync => false;
	public ParameterInfo ParameterInfo => parameter;
	public bool IsOptional => false;
}
