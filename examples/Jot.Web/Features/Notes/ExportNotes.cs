using Jot.Services;

namespace Jot.Web.Features.Notes;

public static class ExportNotes
{
	public static string Handle(NoteService notes) => string.Join('\n', notes.All().Select(n => n.Title));
}
