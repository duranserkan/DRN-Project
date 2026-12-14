using DRN.Framework.Hosting.Middlewares;
using Microsoft.AspNetCore.WebUtilities;

namespace DRN.Test.Unit.Tests.Framework.Hosting.Middlewares;

public class RequestBufferingStateTests
{
    [Theory]
    [DataInlineUnit("application/x-www-form-urlencoded", false, false)]
    [DataInlineUnit("application/x-www-form-urlencoded", true, false)]
    [DataInlineUnit("application/json", false, true)]
    [DataInlineUnit("application/json", true, false)]
    public async Task Credential_Bodies_Should_Be_Omitted_Even_When_Routing_Follows_Buffering(
        string contentType, bool routeFirst, bool expectedBuffered)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.ContentType = contentType;
        context.Request.Body = new MemoryStream(context.Request.HasFormContentType ? "code=probe"u8.ToArray() : """{"code":"probe"}"""u8.ToArray());
        context.Request.ContentLength = context.Request.Body.Length;
        var endpoint = new Endpoint(null, new EndpointMetadataCollection(new SensitiveRequestBodyAttribute()), "credential");
        if (routeFirst) context.SetEndpoint(endpoint);
        var state = RequestBufferingState.TryEnableBuffering(context, new DrnAppFeatures());
        state.IsBuffered.Should().Be(expectedBuffered);
        context.SetEndpoint(endpoint);
        (await RequestBufferingState.ReadBodyAsync(context)).Should().Be("[Request body omitted]");
    }

    [Fact]
    public void ReadBodyAsync_Should_Preserve_Single_Context_Overload()
    {
        var method = typeof(RequestBufferingState).GetMethod(
            nameof(RequestBufferingState.ReadBodyAsync),
            [typeof(HttpContext)]);

        method.Should().NotBeNull();
    }

    /// <summary>
    /// Covers all non-buffering branches of TryEnableBuffering in one parameterized test:
    ///   1. Idempotency  — second call returns the cached state
    ///   2. Disabled     — DisableRequestBuffering = true
    ///   3. No-body      — GET / DELETE / HEAD have no semantic body
    ///   4. Chunked POST — null Content-Length skipped (DoS guard)
    ///   5. Oversized    — Content-Length exceeds the configured limit
    /// </summary>
    [Theory]
    [DataInlineUnit("idempotent", false, "POST", 100L, true)]
    [DataInlineUnit("disabled", true, "POST", 100L, false)]
    [DataInlineUnit("no-body-GET", false, "GET", 100L, false)]
    [DataInlineUnit("no-body-DEL", false, "DELETE", 100L, false)]
    [DataInlineUnit("no-body-HED", false, "HEAD", 100L, false)]
    [DataInlineUnit("chunked", false, "POST", null, false)]
    [DataInlineUnit("oversized", false, "POST", 99999L, false)]
    public void TryEnableBuffering_Should_Return_Correct_State(
        string scenario, bool disableBuffering, string method, long? contentLength, bool expectedBuffered)
    {
        var context = new DefaultHttpContext
        {
            Request =
            {
                Method = method,
                ContentLength = contentLength,
                Body = new NonSeekableStream(new MemoryStream())
            }
        };

        var features = new DrnAppFeatures { DisableRequestBuffering = disableBuffering };
        var state = RequestBufferingState.TryEnableBuffering(context, features);

        if (scenario == "idempotent")
        {
            // Second call must return the exact same cached instance
            var state2 = RequestBufferingState.TryEnableBuffering(context, features);
            state2.Should().BeSameAs(state);
        }

        if (expectedBuffered)
            context.Request.Body.Should().BeOfType<FileBufferingReadStream>();
        else
            context.Request.Body.Should().BeOfType<NonSeekableStream>();

        // The state object is stored in context.Items regardless of outcome
        context.Items.Should().ContainKey(nameof(RequestBufferingState));
    }

    /// <summary>
    /// Verifies that MaxRequestBufferingSize below the 10,000-byte minimum falls back to the
    /// 30,000-byte default, while a value ≥ 10,000 is used as-is.
    /// Validated indirectly: a POST with Content-Length just above the configured limit is NOT buffered,
    /// while the same request with Content-Length just below IS buffered.
    /// </summary>
    [Theory]
    [DataInlineUnit(0, 29999, true)]
    [DataInlineUnit(0, 30001, false)]
    [DataInlineUnit(10000, 9999, true)]
    [DataInlineUnit(10000, 10001, false)]
    [DataInlineUnit(10000, 10000, true)]
    [DataInlineUnit(1, 9999, true)]
    [DataInlineUnit(1, 29999, true)]
    public void TryEnableBuffering_MaxBufferSize_Should_Respect_MinimumFloor(
        int configuredMax,
        int contentLength,
        bool expectedBuffered)
    {
        var context = new DefaultHttpContext
        {
            Request =
            {
                Method = "POST",
                ContentLength = contentLength,
                Body = new MemoryStream()
            }
        };

        var features = new DrnAppFeatures { MaxRequestBufferingSize = configuredMax };

        var state = RequestBufferingState.TryEnableBuffering(context, features);
        state.IsBuffered.Should().Be(expectedBuffered);
    }

    /// <summary>
    /// Covers all non-read branches of ReadBodyAsync in one parameterized async test:
    ///   A. No state in context.Items  → "not initialized" message
    ///   B. Disabled state             → "buffering disabled" message
    ///   C. HasNoBody state (GET)      → "carry no body" message
    ///   D. Null Content-Length POST   → "Content-Length unknown" message
    ///   E. Oversized Content-Length   → "exceeded N byte limit" message
    /// </summary>
    [Theory]
    [DataInlineUnit("no-state", false, "GET", null, "[Request body not captured: buffering state not initialized]")]
    [DataInlineUnit("disabled", true, "POST", 100, "[Request body not captured: buffering disabled via DrnAppFeatures.DisableRequestBuffering]")]
    [DataInlineUnit("no-body", false, "GET", 100, "[Request body not captured: GET requests typically carry no body]")]
    [DataInlineUnit("chunked", false, "POST", null, "[Request body not captured: Content-Length unknown, buffering skipped to prevent DoS]")]
    [DataInlineUnit("oversized", false, "POST", 99999, "[Request body not captured: Content-Length 99999 exceeded 30000 byte limit]")]
    public async Task ReadBodyAsync_Should_Return_Reason_When_Not_Buffered(
        string scenario,
        bool disableBuffering,
        string method,
        int? contentLength,
        string expectedMessage)
    {
        var context = new DefaultHttpContext
        {
            Request =
            {
                Method = method,
                ContentLength = contentLength,
                Body = new MemoryStream()
            }
        };

        if (scenario != "no-state")
        {
            var features = new DrnAppFeatures { DisableRequestBuffering = disableBuffering };
            RequestBufferingState.TryEnableBuffering(context, features);
        }

        var result = await RequestBufferingState.ReadBodyAsync(context);

        result.Should().Be(expectedMessage);
    }

    /// <summary>
    /// Verifies that ReadBodyAsync returns the actual body content when buffering was enabled,
    /// and resets the stream position so subsequent reads remain possible.
    /// </summary>

    [Fact]
    public async Task ReadBodyAsync_Should_Return_Body_And_Reset_Stream_Position()
    {
        const string bodyContent = "{ \"hello\": \"world\" }";
        var bodyBytes = System.Text.Encoding.UTF8.GetBytes(bodyContent);

        var context = new DefaultHttpContext
        {
            Request =
            {
                Method = "POST",
                ContentLength = bodyBytes.Length,
                Body = new ShortReadStream(bodyBytes)
            }
        };

        var features = new DrnAppFeatures();
        RequestBufferingState.TryEnableBuffering(context, features);

        var result = await RequestBufferingState.ReadBodyAsync(context);

        result.Should().Be(bodyContent);

        // Stream must be rewound so downstream middleware can still read it
        context.Request.Body.Position.Should().Be(0);
    }

    private sealed class ShortReadStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(3, buffer.Length)], cancellationToken);
    }

    [Fact]
    public async Task ReadBodyAsync_Should_Honor_Explicit_None_When_Request_Is_Aborted()
    {
        const string bodyContent = "{ \"hello\": \"world\" }";
        var bodyBytes = System.Text.Encoding.UTF8.GetBytes(bodyContent);

        using var requestCancellation = new CancellationTokenSource();
        await requestCancellation.CancelAsync();
        var context = new DefaultHttpContext
        {
            RequestAborted = requestCancellation.Token,
            Request =
            {
                Method = "POST",
                ContentLength = bodyBytes.Length,
                Body = new MemoryStream(bodyBytes)
            }
        };

        RequestBufferingState.TryEnableBuffering(context, new DrnAppFeatures());

        var result = await RequestBufferingState.ReadBodyAsync(context, CancellationToken.None);

        result.Should().Be(bodyContent);
        context.Request.Body.Position.Should().Be(0);
    }

    [Fact]
    public async Task ReadBodyAsync_Should_Reset_Stream_Position_When_Read_Is_Cancelled()
    {
        var bodyBytes = System.Text.Encoding.UTF8.GetBytes("{ \"hello\": \"world\" }");
        var context = new DefaultHttpContext
        {
            Request =
            {
                Method = "POST",
                ContentLength = bodyBytes.Length,
                Body = new PartiallyReadingCancelledStream(bodyBytes)
            }
        };

        RequestBufferingState.TryEnableBuffering(context, new DrnAppFeatures());
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        Func<Task> action = () => RequestBufferingState.ReadBodyAsync(context, cancellation.Token);

        await action.Should().ThrowAsync<OperationCanceledException>();
        context.Request.Body.Position.Should().Be(0);
    }
}

public sealed class PartiallyReadingCancelledStream(byte[] buffer) : MemoryStream(buffer)
{
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        AdvancePosition();
        return Task.FromCanceled<int>(cancellationToken);
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        AdvancePosition();
        return ValueTask.FromCanceled<int>(cancellationToken);
    }

    private void AdvancePosition() => Position = Math.Min(Position + 1, Length);
}

public class NonSeekableStream(Stream innerStream) : Stream
{
    // This is the key: tell the caller seeking is not supported
    public override bool CanSeek => false;
    
    public override bool CanRead => innerStream.CanRead;
    public override bool CanWrite => innerStream.CanWrite;
    public override long Length => throw new NotSupportedException();
    public override long Position 
    { 
        get => innerStream.Position; 
        set => throw new NotSupportedException(); 
    }

    public override void Flush() => innerStream.Flush();

    public override int Read(byte[] buffer, int offset, int count) 
        => innerStream.Read(buffer, offset, count);

    public override long Seek(long offset, SeekOrigin origin) 
        => throw new NotSupportedException("This stream does not support seeking.");

    public override void SetLength(long value) 
        => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) 
        => innerStream.Write(buffer, offset, count);
}
