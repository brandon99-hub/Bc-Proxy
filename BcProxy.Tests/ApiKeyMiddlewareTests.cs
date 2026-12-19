using BcProxy.Middleware;

namespace BcProxy.Tests;

public class ApiKeyMiddlewareTests
{
    [Fact]
    public void The_exact_key_matches() => Assert.True(ApiKeyMiddleware.KeysMatch("abc123", "abc123"));

    [Theory]
    [InlineData("")]
    [InlineData("abc12")]
    [InlineData("abc1234")]
    [InlineData("ABC123")]
    public void Anything_else_is_rejected(string provided) => Assert.False(ApiKeyMiddleware.KeysMatch(provided, "abc123"));
}
