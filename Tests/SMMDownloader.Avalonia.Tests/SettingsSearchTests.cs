namespace SMMDownloader.Avalonia.Tests;

public sealed class SettingsSearchTests
{
    private static readonly string[] Section =
        ["Downloads", "Download Thumbnails on search", "Proxy address", "Clear thumbnail cache"];

    [Theory]
    [InlineData("thumbnail", true)]
    [InlineData("THUMBNAIL cache", true)]
    [InlineData("proxy", true)]
    [InlineData("downloads clear", true)]
    [InlineData("backup", false)]
    [InlineData("thumbnail backup", false)]
    public void AllWordsMustAppearSomewhereInTheSection(string query, bool expected) =>
        Assert.Equal(expected, MainWindow.TextsMatch(Section, query));
}
