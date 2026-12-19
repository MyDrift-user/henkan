using Henkan.Core.Conversion;
using Xunit;

namespace Henkan.Core.Tests;

public sealed class CommandLineTextTests
{
    [Theory]
    [InlineData("a b  c", new[] { "a", "b", "c" })]
    [InlineData("\"C:\\My Files\\x.png\" y", new[] { "C:\\My Files\\x.png", "y" })]
    [InlineData("\"C:\\My Folder\\\\\" next", new[] { "C:\\My Folder\\", "next" })]
    [InlineData("C:\\a\\b.png", new[] { "C:\\a\\b.png" })]
    [InlineData("say \\\"hi\\\"", new[] { "say", "\"hi\"" })]
    [InlineData("\"\" x", new[] { "", "x" })]
    public void SplitsLikeTheCRuntime(string line, string[] expected) =>
        Assert.Equal(expected, CommandLineText.Split(line));
}
