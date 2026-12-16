// Passing an async lambda to the synchronous Use is a mistake the compiler would report as an unrelated conversion error.
// These overloads match it so the message says what to do instead. They are errors to call and are never called.
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Nullean.Plumb;

public sealed partial class ListOperation<T, TService> where T : class where TService : class
{
	[Obsolete("A Task or ValueTask-returning delegate was passed to Use, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	[OverloadResolutionPriority(-1)]
	public ListOperation<T, TService> Use(Func<TService, Task<IReadOnlyList<T>>> call) => throw new NotSupportedException();

	[Obsolete("A Task or ValueTask-returning delegate was passed to Use, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	[OverloadResolutionPriority(-1)]
	public ListOperation<T, TService> Use(Func<TService, RequestContext, Task<IReadOnlyList<T>>> call) => throw new NotSupportedException();
}

public sealed partial class ListQueryOperation<T, TQuery, TService> where T : class where TQuery : class where TService : class
{
	[Obsolete("A Task or ValueTask-returning delegate was passed to Use, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	[OverloadResolutionPriority(-1)]
	public ListOperation<T, TService> Use(Func<TService, TQuery, Task<IReadOnlyList<T>>> call) => throw new NotSupportedException();

	[Obsolete("A Task or ValueTask-returning delegate was passed to Use, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	[OverloadResolutionPriority(-1)]
	public ListOperation<T, TService> Use(Func<TService, TQuery, RequestContext, Task<IReadOnlyList<T>>> call) => throw new NotSupportedException();
}

public sealed partial class ShowOperation<T, TId, TService> where T : class where TService : class
{
	[Obsolete("A Task or ValueTask-returning delegate was passed to Use, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	[OverloadResolutionPriority(-1)]
	public ShowOperation<T, TId, TService> Use(Func<TService, TId, Task<T?>> call) => throw new NotSupportedException();

	[Obsolete("A Task or ValueTask-returning delegate was passed to Use, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	[OverloadResolutionPriority(-1)]
	public ShowOperation<T, TId, TService> Use(Func<TService, TId, RequestContext, Task<T?>> call) => throw new NotSupportedException();
}

public sealed partial class CreateOperation<T, TService> where T : class where TService : class
{
	[Obsolete("A Task or ValueTask-returning delegate was passed to Use, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	[OverloadResolutionPriority(-1)]
	public CreateOperation<T, TService> Use(Func<TService, T, Task<T>> call) => throw new NotSupportedException();

	[Obsolete("A Task or ValueTask-returning delegate was passed to Use, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	[OverloadResolutionPriority(-1)]
	public CreateOperation<T, TService> Use(Func<TService, T, RequestContext, Task<T>> call) => throw new NotSupportedException();

	[Obsolete("A Task or ValueTask-returning delegate was passed to UseResult, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	[OverloadResolutionPriority(-1)]
	public CreateOperation<T, TService> UseResult(Func<TService, T, Task<Result<T>>> call) => throw new NotSupportedException();

	[Obsolete("A Task or ValueTask-returning delegate was passed to UseResult, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	[OverloadResolutionPriority(-1)]
	public CreateOperation<T, TService> UseResult(Func<TService, T, RequestContext, Task<Result<T>>> call) => throw new NotSupportedException();
}

public sealed partial class UpdateOperation<T, TId, TService> where T : class where TService : class
{
	[Obsolete("A Task or ValueTask-returning delegate was passed to Use, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	[OverloadResolutionPriority(-1)]
	public UpdateOperation<T, TId, TService> Use(Func<TService, TId, T, Task<T?>> call) => throw new NotSupportedException();

	[Obsolete("A Task or ValueTask-returning delegate was passed to Use, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	[OverloadResolutionPriority(-1)]
	public UpdateOperation<T, TId, TService> Use(Func<TService, TId, T, RequestContext, Task<T?>> call) => throw new NotSupportedException();

	[Obsolete("A Task or ValueTask-returning delegate was passed to UseResult, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	[OverloadResolutionPriority(-1)]
	public UpdateOperation<T, TId, TService> UseResult(Func<TService, TId, T, Task<Result<T>>> call) => throw new NotSupportedException();

	[Obsolete("A Task or ValueTask-returning delegate was passed to UseResult, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	[OverloadResolutionPriority(-1)]
	public UpdateOperation<T, TId, TService> UseResult(Func<TService, TId, T, RequestContext, Task<Result<T>>> call) => throw new NotSupportedException();
}

public sealed partial class DeleteOperation<T, TId, TService> where T : class where TService : class
{
	[Obsolete("A Task or ValueTask-returning delegate was passed to Use, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	[OverloadResolutionPriority(-1)]
	public DeleteOperation<T, TId, TService> Use(Func<TService, TId, Task<bool>> call) => throw new NotSupportedException();

	[Obsolete("A Task or ValueTask-returning delegate was passed to Use, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	[OverloadResolutionPriority(-1)]
	public DeleteOperation<T, TId, TService> Use(Func<TService, TId, RequestContext, Task<bool>> call) => throw new NotSupportedException();

	[Obsolete("A Task or ValueTask-returning delegate was passed to UseResult, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	[OverloadResolutionPriority(-1)]
	public DeleteOperation<T, TId, TService> UseResult(Func<TService, TId, Task<Result<T>?>> call) => throw new NotSupportedException();

	[Obsolete("A Task or ValueTask-returning delegate was passed to UseResult, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	[OverloadResolutionPriority(-1)]
	public DeleteOperation<T, TId, TService> UseResult(Func<TService, TId, RequestContext, Task<Result<T>?>> call) => throw new NotSupportedException();
}

public sealed partial class ItemAction<T, TId, TService> where T : class where TService : class
{
	[Obsolete("A Task or ValueTask-returning delegate was passed to Use, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	public ItemAction<T, TId, TService> Use(Func<TService, TId, Task> call) => throw new NotSupportedException();

	[Obsolete("A Task or ValueTask-returning delegate was passed to Use, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	public ItemAction<T, TId, TService> Use(Func<TService, TId, RequestContext, Task> call) => throw new NotSupportedException();
}

public sealed partial class InputAction<T, TInput, TId, TService>
{
	[Obsolete("A Task or ValueTask-returning delegate was passed to Use, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	public InputAction<T, TInput, TId, TService> Use(Func<TService, TId, TInput, Task> call) => throw new NotSupportedException();

	[Obsolete("A Task or ValueTask-returning delegate was passed to Use, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	public InputAction<T, TInput, TId, TService> Use(Func<TService, TId, TInput, RequestContext, Task> call) => throw new NotSupportedException();
}

public sealed partial class CollectionAction<TId, TService> where TService : class
{
	[Obsolete("A Task or ValueTask-returning delegate was passed to Use, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	public CollectionAction<TId, TService> Use(Func<TService, Task> call) => throw new NotSupportedException();

	[Obsolete("A Task or ValueTask-returning delegate was passed to Use, which runs synchronously and would not wait for it. Use UseAsync, which takes a CancellationToken and returns a ValueTask.", error: true)]
	[EditorBrowsable(EditorBrowsableState.Never)]
	public CollectionAction<TId, TService> Use(Func<TService, RequestContext, Task> call) => throw new NotSupportedException();
}
