namespace Nullean.Plumb.Testing;

/// <summary>What the assertions throw. Every test framework fails a test on an exception, so none is needed here.</summary>
public sealed class PlumbTestException(string message) : Exception(message);
