using System.Net;
using System.Text;
using FlowForge.Services.ExecutionEngine;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace FlowForge.Tests;

public class CallApiAndSsrfTests
{
    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("10.0.0.1", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.254", true)]
    [InlineData("192.168.1.10", true)]
    [InlineData("169.254.169.254", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("0.0.0.1", true)]
    [InlineData("224.0.0.1", true)]
    [InlineData("255.255.255.255", true)]
    [InlineData("::1", true)]
    [InlineData("::", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fc00::1", true)]
    [InlineData("fd12:3456::1", true)]
    [InlineData("ff02::1", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("::ffff:169.254.169.254", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("1.1.1.1", false)]
    [InlineData("172.32.0.1", false)]
    [InlineData("2606:4700:4700::1111", false)]
    public void SsrfProtection_IsBlockedAddress_ClassifiesRangesCorrectly(string ip, bool expectedBlocked)
    {
        var address = IPAddress.Parse(ip);
        Assert.Equal(expectedBlocked, SsrfProtection.IsBlockedAddress(address));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{invalid}")]
    [InlineData("{\"url\":\"file:///etc/passwd\",\"method\":\"GET\"}")]
    [InlineData("{\"url\":\"https://user:pass@example.com\",\"method\":\"GET\"}")]
    [InlineData("{\"url\":\"https://example.com\",\"method\":\"TRACE\"}")]
    [InlineData("{\"url\":\"https://example.com\",\"method\":\"GET\",\"headers\":{\"Host\":\"evil.com\"}}")]
    public async Task CallApiActionHandler_InvalidConfig_ReturnsNonRetryableFailure(string configJson)
    {
        var handler = CreateHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));

        var result = await handler.ExecuteAsync(configJson);

        Assert.False(result.Success);
        Assert.False(result.IsRetryable);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, true, false)]
    [InlineData(HttpStatusCode.Created, true, false)]
    [InlineData(HttpStatusCode.Found, false, false)]
    [InlineData(HttpStatusCode.NotFound, false, false)]
    [InlineData(HttpStatusCode.RequestTimeout, false, true)]
    [InlineData(HttpStatusCode.TooManyRequests, false, true)]
    [InlineData(HttpStatusCode.InternalServerError, false, true)]
    public async Task CallApiActionHandler_StatusCodes_ClassifiedCorrectly(
        HttpStatusCode statusCode,
        bool expectedSuccess,
        bool expectedRetryable)
    {
        var handler = CreateHandler(_ => new HttpResponseMessage(statusCode)
        {
            Content = new StringContent("response-body", Encoding.UTF8, "text/plain")
        });

        var result = await handler.ExecuteAsync("{\"url\":\"https://example.com/api\",\"method\":\"GET\"}");

        Assert.Equal(expectedSuccess, result.Success);
        Assert.Equal(expectedRetryable, result.IsRetryable);
        Assert.Contains(((int)statusCode).ToString(), result.Output);
    }

    [Fact]
    public async Task CallApiActionHandler_SsrfBlockedException_ReturnsGenericNonRetryableError()
    {
        var handler = CreateHandler(_ => throw new HttpRequestException("127.0.0.1 blocked", new SsrfBlockedException()));

        var result = await handler.ExecuteAsync("{\"url\":\"http://internal.test\",\"method\":\"GET\"}");

        Assert.False(result.Success);
        Assert.False(result.IsRetryable);
        Assert.Equal(SsrfProtection.BlockedMessage, result.ErrorMessage);
        Assert.DoesNotContain("127.0.0.1", result.ErrorMessage);
    }

    [Fact]
    public async Task CallApiActionHandler_ExecutorCancellation_RethrowsOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var handler = CreateHandler((_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            handler.ExecuteAsync("{\"url\":\"https://example.com\",\"method\":\"GET\"}", cts.Token));
    }

    [Fact]
    public async Task CallApiActionHandler_RequestHeaderValuesAndBody_NeverLeakToResult()
    {
        const string secretHeader = "super-secret-header-token";
        const string secretBody = "super-secret-request-payload";

        var handler = CreateHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("bad request", Encoding.UTF8, "text/plain")
        });

        var config = $$"""
            {"url":"https://example.com","method":"POST","headers":{"Authorization":"Bearer {{secretHeader}}"},"body":"{{secretBody}}"}
            """;

        var result = await handler.ExecuteAsync(config);

        Assert.DoesNotContain(secretHeader, result.Output ?? string.Empty);
        Assert.DoesNotContain(secretHeader, result.ErrorMessage ?? string.Empty);
        Assert.DoesNotContain(secretBody, result.Output ?? string.Empty);
        Assert.DoesNotContain(secretBody, result.ErrorMessage ?? string.Empty);
    }

    [Fact]
    public async Task CallApiActionHandler_PostWithoutIdempotencyKey_DoesNotRetry500OrTimeout()
    {
        var serverErrorHandler = CreateHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var timeoutHandler = CreateHandler((_, _) => throw new TaskCanceledException("Timed out"));

        const string postConfig = "{\"url\":\"https://example.com/orders\",\"method\":\"POST\",\"body\":\"{\\\"amount\\\":10}\"}";

        var serverErrorResult = await serverErrorHandler.ExecuteAsync(postConfig);
        var timeoutResult = await timeoutHandler.ExecuteAsync(postConfig);

        Assert.False(serverErrorResult.Success);
        Assert.False(serverErrorResult.IsRetryable);
        Assert.False(timeoutResult.Success);
        Assert.False(timeoutResult.IsRetryable);
    }

    [Fact]
    public async Task CallApiActionHandler_PostWithIdempotencyKeyOr429_Retries()
    {
        var serverErrorHandler = CreateHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var rateLimitedHandler = CreateHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));

        var withKey = await serverErrorHandler.ExecuteAsync(
            "{\"url\":\"https://example.com/orders\",\"method\":\"POST\",\"headers\":{\"Idempotency-Key\":\"order-123\"}}");
        var rateLimited = await rateLimitedHandler.ExecuteAsync(
            "{\"url\":\"https://example.com/orders\",\"method\":\"POST\"}");

        Assert.False(withKey.Success);
        Assert.True(withKey.IsRetryable);
        Assert.False(rateLimited.Success);
        Assert.True(rateLimited.IsRetryable);
    }

    private static CallApiActionHandler CreateHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) =>
        CreateHandler((req, _) => Task.FromResult(responder(req)));

    private static CallApiActionHandler CreateHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory
            .Setup(f => f.CreateClient(CallApiActionHandler.HttpClientName))
            .Returns(new HttpClient(new StubHttpMessageHandler(responder)));

        return new CallApiActionHandler(factory.Object, NullLogger<CallApiActionHandler>.Instance);
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => responder(request, cancellationToken);
    }
}
