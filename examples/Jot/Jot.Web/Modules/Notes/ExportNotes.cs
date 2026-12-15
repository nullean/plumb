using Jot.Services;

namespace Jot.Web.Modules.Notes;

public static class ExportNotes
{
	public static string Handle(NoteService notes) => string.Join('\n', notes.All().Select(n => n.Title));
}
