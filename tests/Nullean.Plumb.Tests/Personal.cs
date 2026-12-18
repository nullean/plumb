using System.ComponentModel.DataAnnotations;
using Nullean.Entities;

namespace Nullean.Plumb.Tests;

/// <summary>A row somebody owns, erased by deleting it.</summary>
public sealed record Entry
{
	public int Id { get; init; }

	public string Owner { get; init; } = "";

	public string Text { get; init; } = "";
}

/// <summary>A row somebody owns that has to stay: it is anonymised.</summary>
[Constraints]
public sealed partial record Bill
{
	public int Id { get; init; }

	public string Owner { get; init; } = "";

	[Required(ErrorMessage = "A bill names who pays.")]
	public string Payer { get; init; } = "";

	public decimal Amount { get; init; }
}

public sealed class PersonalStore
{
	public List<Entry> Entries { get; } =
	[
		new Entry { Id = 1, Owner = "ada", Text = "mine" },
		new Entry { Id = 2, Owner = "ada", Text = "also mine" },
		new Entry { Id = 3, Owner = "grace", Text = "hers" }
	];

	public List<Bill> Bills { get; } =
	[
		new Bill { Id = 1, Owner = "ada", Payer = "Ada Lovelace", Amount = 10 },
		new Bill { Id = 2, Owner = "grace", Payer = "Grace Hopper", Amount = 20 }
	];
}

public sealed class EntriesModule : Module<Entry, int, PersonalStore>
{
	protected override void Configure(ModuleBuilder<Entry, int, PersonalStore> f)
	{
		f.Show.Use((s, id) => s.Entries.FirstOrDefault(e => e.Id == id));
		f.Delete.Use((s, id) => s.Entries.RemoveAll(e => e.Id == id) > 0);
		f.PersonalData((s, r) => [.. s.Entries.Where(e => e.Owner == r.User.Identity!.Name)]);
	}
}

public sealed class BillsModule : Module<Bill, int, PersonalStore>
{
	public static Func<Bill, Bill> Anonymise { get; set; } = b => b with { Payer = "erased" };

	protected override void Configure(ModuleBuilder<Bill, int, PersonalStore> f)
	{
		f.Show.Use((s, id) => s.Bills.FirstOrDefault(b => b.Id == id));
		f.Update.Use((s, id, bill) =>
		{
			s.Bills[s.Bills.FindIndex(b => b.Id == id)] = bill;
			return bill;
		});
		f.PersonalData((s, r) => [.. s.Bills.Where(b => b.Owner == r.User.Identity!.Name)], b => Anonymise(b));
	}
}
