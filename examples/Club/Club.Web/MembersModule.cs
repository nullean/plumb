using Nullean.Plumb;

namespace Club.Web;

[Module("/members")]
public sealed class MembersModule : Module<Member, int, MemberStore>
{
	protected override void Configure(ModuleBuilder<Member, int, MemberStore> f)
	{
		f.List.Query<MemberSearch>().UsePaged((members, search) => members.Page(search)).Limit(100);
		f.Show.Use((members, id) => members.Find(id));
		f.Create.Use((members, member) => members.Add(member));
		f.Update.Use((members, id, member) => members.Replace(id, member));
		f.Patch.Use((members, id, patch) => members.Replace(id, patch.Value));
		f.Delete.Use((members, id) => members.Remove(id));
		f.Action("suspend").When(member => !member.Suspended).Use((members, id) => members.Suspend(id));
		f.Action("restore").When(member => member.Suspended).Use((members, id) => members.Restore(id));
		f.Action<SetPassword>("set-password").Use((members, id, input) => members.SetPassword(id, input.Password));
	}
}
