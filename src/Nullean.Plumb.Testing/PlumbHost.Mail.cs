using Microsoft.Extensions.DependencyInjection;

namespace Nullean.Plumb.Testing;

public sealed partial class PlumbHost
{
	/// <summary>
	/// The mail the app has sent, when it says <c>AddMail(o =&gt; o.Memory())</c>: <c>host.Mail.Sent</c>. Say <c>o.Run = false</c> as well, so that nothing
	/// is sent until <see cref="DeliverMailAsync"/> is called.
	/// </summary>
	public MemoryMailSender Mail => Services.GetRequiredService<MemoryMailSender>();

	/// <summary>Sends what the app has queued, with its retries, and returns how many mails went.</summary>
	public Task<int> DeliverMailAsync(CancellationToken cancellation = default) => Services.GetRequiredService<IMailOutbox>().DeliverAsync(cancellation);
}
