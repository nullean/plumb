namespace Other;

public sealed class LedgerJobs : Nullean.Plumb.Module<Nullean.Plumb.Tests.Ledger>
{
	protected override void Configure(Nullean.Plumb.ModuleBuilder<Nullean.Plumb.Tests.Ledger> f) =>
		f.FireAndForget("x").Use((_, _) =>
		{ });
}
