namespace Fixtures.Views;

public record ChromeModel(string Title);

public sealed record SectionModel(string Title, string Section) : ChromeModel(Title);
