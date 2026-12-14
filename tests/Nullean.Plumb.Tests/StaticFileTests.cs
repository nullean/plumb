using AwesomeAssertions;
using Nullean.Plumb.Assets;

namespace Nullean.Plumb.Tests;

/// <summary>This project lists files as PlumbStatic, so these members exist only if the targets and the generator agree.</summary>
public class StaticFileTests
{
	[Test]
	public void ReadsTextByTheNameOfItsPath()
	{
		Static.StaticSiteCss.ReadString().Should().Be("body { color: rebeccapurple; }\n/* café */\n");
		Static.StaticSiteCss.Path.Should().Be("Static/site.css");
		Static.StaticSiteCss.ContentType.Should().Be("text/css");
	}

	[Test]
	public async Task StreamsBytesAsTheyAre()
	{
		await using var stream = Static.StaticImagesLogoDarkPng.OpenRead();
		using var read = new MemoryStream();
		await stream.CopyToAsync(read);

		read.ToArray().Should().Equal(0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 0x00, 0xff, 0xfe, 0x00);
		Static.StaticImagesLogoDarkPng.ContentType.Should().Be("image/png");
	}

	[Test]
	public void ALinkGivesTheName() => Static.LinkedPageHtml.Path.Should().Be("linked/page.html");
}
