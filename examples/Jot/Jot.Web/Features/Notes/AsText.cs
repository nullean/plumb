using System.Buffers;
using System.Text;
using Jot.Domain;
using Nullean.Plumb;

namespace Jot.Web.Features.Notes;

internal static class AsText
{
	// written straight into the response's pipe
	public static Download From(Note note) =>
		Download.Write(
			async (pipe, cancellation) =>
			{
				Encoding.UTF8.GetBytes(note.Title + "\n\n" + note.Body, pipe);
				_ = await pipe.FlushAsync(cancellation);
			},
			"text/plain; charset=utf-8",
			"note.txt"
		);
}
