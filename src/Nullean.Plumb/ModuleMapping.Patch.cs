using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Nullean.Plumb;

internal sealed partial class ModuleMapper<T, TId, TService>
{
	// PATCH {id}: what Update does with the body, which is the stored record with the patch merged into it
	private void MapPatch()
	{
		if (!_describe || Replaced(_f.Patch) || _f.Patch.Call is not { } call || _f.Show.Call is not { } find)
			return;

		var handler = Handler(false, async (context, representation) =>
		{
			if (!_key.TryRead(context, out var id) || await find(Service(context), id, Request(context)).ConfigureAwait(false) is not { } current)
			{
				await NotFound(context, representation).ConfigureAwait(false);
				return;
			}
			// a patch may not do what an update may not
			if (
				!await Permitted(context, representation, _f.Update, current).ConfigureAwait(false) ||
				!await Permitted(context, representation, _f.Patch, current).ConfigureAwait(false)
			)
				return;
			if (!Patching.CanRead(context.Request))
			{
				var unsupported = Problems.Of(
					StatusCodes.Status415UnsupportedMediaType,
					"Unsupported media type.",
					$"A patch is sent as {Patching.MediaType} or application/json."
				);
				await representation.WriteAsync(context, new Reply<T>.Failed(unsupported)).ConfigureAwait(false);
				return;
			}
			var (fresh, expected) = await Precondition(context, representation, current).ConfigureAwait(false);
			if (!fresh)
				return;
			var (read, problem) = await Patching.ReadAsync(context, current).ConfigureAwait(false);
			if (read is not { } patched)
			{
				await representation.WriteAsync(context, new Reply<T>.Failed(problem!)).ConfigureAwait(false);
				return;
			}
			var next = shape.WithId(patched.Value, id);
			var target = Existing(context, id) with { Version = expected };
			var bound = new Bound<T>(next, null, []);
			var violations = Check(context, bound, set => set.Check(current, next, TimeProviderOf(context)));
			if (await Rejected(context, representation, violations, next, target).ConfigureAwait(false))
				return;

			var request = Request(context) with { ExpectedVersion = expected };
			var result = await Guard(
				context,
				representation,
				next,
				target,
				() => call(Service(context), id, new Patch<T>(next, patched.Fields), request)
			).ConfigureAwait(false);
			if (result is not { } outcome)
				return;
			if (outcome.Value is null)
			{
				await NotFound(context, representation).ConfigureAwait(false);
				return;
			}
			if (outcome.Value is T changed)
				Tag(context, changed);
			await Publish(context, ChangeKind.Updated, Format(id), outcome.Value as T).ConfigureAwait(false);
			await representation.WriteAsync(context, new Reply<T>.Changed(outcome.Value, target.Action, [.. violations, .. outcome.Notices])).ConfigureAwait(
				false
			);
		});

		_f.Patch.Conventions.Add(static endpoint => endpoint.WithMetadata(new PatchBody(typeof(T))));
		Described(
			_f.Patch,
			HttpMethods.Patch,
			_key.ItemTemplate,
			handler,
			id: true,
			accepts: null,
			answer: new Answer(StatusCodes.Status200OK, typeof(T), Noticed: true),
			errors: [
				StatusCodes.Status400BadRequest,
				StatusCodes.Status404NotFound,
				StatusCodes.Status409Conflict,
				StatusCodes.Status415UnsupportedMediaType,
				.. Preconditions
			]
		);
	}
}
