namespace Nullean.Plumb.Tests.Views;

public record ChromeModel(string Title);

public sealed record SectionModel(string Title, string Section) : ChromeModel(Title);
