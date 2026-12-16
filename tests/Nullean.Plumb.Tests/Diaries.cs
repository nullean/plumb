using Microsoft.AspNetCore.Authorization;

namespace Nullean.Plumb.Tests;

public interface IAuthored
{
	string Author { get; }
}

/// <summary>Anyone may read one; only its author may change it.</summary>
public sealed record Blog : IAuthored
{
	public int Id { get; init; }
	public string Author { get; init; } = "";
}

public sealed record Diary : IAuthored
{
	public int Id { get; init; }
	public string Author { get; init; } = "";
	public string Text { get; init; } = "";
	public bool Closed { get; init; }
}

public sealed record Note
{
	public string Text { get; init; } = "";
}

public sealed class DiaryStore
{
	/// <summary>Everything a call did, so a refused request can be shown to have done nothing.</summary>
	public List<string> Done { get; } = [];

	public static Diary? Find(int id) => id switch
	{
		1 => new Diary { Id = 1, Author = "ada", Text = "Dear diary" },
		2 => new Diary { Id = 2, Author = "ada", Text = "Shut", Closed = true },
		_ => null
	};
}

public sealed class AuthorOnly : IAuthorizationRequirement;

public sealed class AuthorOnlyHandler : AuthorizationHandler<AuthorOnly, IAuthored>
{
	protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, AuthorOnly requirement, IAuthored resource)
	{
		if (context.User.Identity?.Name == resource.Author)
			context.Succeed(requirement);
		return Task.CompletedTask;
	}
}

public sealed class DiariesModule : Module<Diary, int, DiaryStore>
{
	public const string Policy = "author";

	protected override void Configure(ModuleBuilder<Diary, int, DiaryStore> f)
	{
		f.Show.Authorize(Policy).Use((_, id) => DiaryStore.Find(id));
		f
			.Update
			.Authorize(Policy)
			.When(d => !d.Closed)
			.Use((s, _, diary) =>
			{
				s.Done.Add("update");
				return diary;
			});
		// no policy of its own: a patch may not do what an update may not
		f.Patch.Use((s, _, patch) =>
		{
			s.Done.Add("patch");
			return patch.Value;
		});
		f
			.Delete
			.Authorize(Policy)
			.Use((s, _) =>
			{
				s.Done.Add("delete");
				return true;
			});
		f.Action("close").Authorize(Policy).When(d => !d.Closed).Use((s, _) => s.Done.Add("close"));
		f.Action<Note>("annotate").Authorize(Policy).Use((s, _, _) => s.Done.Add("annotate"));
		f
			.Download("export")
			.Authorize(Policy)
			.Use((s, _) =>
			{
				s.Done.Add("export");
				return Download.Stream(new MemoryStream([1]), "text/plain");
			});
		// the file exists, the item does not: a policy has nothing to allow
		f
			.Upload("attach")
			.Authorize(Policy)
			.UseAsync((s, _, _, _) =>
			{
				s.Done.Add("attach");
				return ValueTask.FromResult(true);
			});
	}
}

public sealed class BlogsModule : Module<Blog, int, DiaryStore>
{
	protected override void Configure(ModuleBuilder<Blog, int, DiaryStore> f)
	{
		f.Show.Use((_, id) => new Blog { Id = id, Author = "ada" });
		f.Update.Authorize(DiariesModule.Policy).Use((_, _, blog) => blog);
		f.Delete.Authorize(DiariesModule.Policy).Use((_, _) => true);
		f.Action("pin").Authorize(DiariesModule.Policy).Use((_, _) => true);
	}
}
