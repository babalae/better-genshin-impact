using System.Net;
using System.Net.Http;
using System.Text;
using BetterGenshinImpact.Service.Notification.Model;
using BetterGenshinImpact.Service.Notifier;
using BetterGenshinImpact.Service.Notifier.Exception;

namespace BetterGenshinImpact.UnitTest.ServiceTests.NotificationTests;

/// <summary>
/// 在 HTTP 边界检查 ServerChan 通知器对 Max / SC3 / Turbo 路由、表单负载与错误处理的约束，不向外部发送通知。
/// </summary>
public class ServerChanNotifierTests
{
    /// <summary>
    /// ServerChan Max SendKey 应路由到 max.ft07.com 并严格保留大小写，同时发送兼容的表单负载。
    /// </summary>
    [Fact]
    public async Task SendAsync_MaxSendKey_PostsToMaxEndpointAndPreservesCase()
    {
        const string sendKey = "scx-12345-AbCdEfGhIjKlMnOpQrStUvWx";
        using var handler = new RecordingHandler();
        using var client = new HttpClient(handler);
        var notifier = new ServerChanNotifier(client, sendKey);
        var timestamp = new DateTime(2026, 12, 5, 17, 30, 0);

        await notifier.SendAsync(new BaseNotificationData
        {
            Message = "测试通知消息 & 特殊字符",
            Timestamp = timestamp
        });

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://12345.max.ft07.com/scx-12345-AbCdEfGhIjKlMnOpQrStUvWx.send", request.Url);
        Assert.Equal("application/x-www-form-urlencoded", request.MediaType);
        Assert.Equal("utf-8", request.CharSet);

        var form = ParseFormUrlEncoded(request.Body!);
        Assert.Equal("BetterGI·更好的原神", form["title"]);
        Assert.Contains("**时间**: 2026-12-05 17:30:00", form["desp"]);
        Assert.Contains("**消息**: 测试通知消息 & 特殊字符", form["desp"]);
    }

    /// <summary>
    /// SendKey 前后包含空白字符时应先裁剪再路由。
    /// </summary>
    [Fact]
    public async Task SendAsync_MaxSendKeyWithWhitespace_TrimsAndPostsToMaxEndpoint()
    {
        using var handler = new RecordingHandler();
        using var client = new HttpClient(handler);
        var notifier = new ServerChanNotifier(client, "  \t scx-12345-AbCdEfGhIjKlMnOpQrStUvWx \r\n ");

        await notifier.SendAsync(new BaseNotificationData { Message = "trim test" });

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://12345.max.ft07.com/scx-12345-AbCdEfGhIjKlMnOpQrStUvWx.send", request.Url);
    }

    /// <summary>
    /// ServerChan Max SendKey 的 UID 边界（1 位到 20 位正整数）均应正确路由并保留大小写。
    /// </summary>
    [Theory]
    [InlineData("scx-1-a", "https://1.max.ft07.com/scx-1-a.send")]
    [InlineData("scx-12345678901234567890-AbC-123", "https://12345678901234567890.max.ft07.com/scx-12345678901234567890-AbC-123.send")]
    public async Task SendAsync_MaxSendKeyUidBoundaries_PostsToExpectedEndpoint(string sendKey, string expectedUrl)
    {
        using var handler = new RecordingHandler();
        using var client = new HttpClient(handler);
        var notifier = new ServerChanNotifier(client, sendKey);

        await notifier.SendAsync(new BaseNotificationData { Message = "boundary test" });

        var request = Assert.Single(handler.Requests);
        Assert.Equal(expectedUrl, request.Url);
    }

    /// <summary>
    /// ServerChan3 (sctp) SendKey 应继续路由到 push.ft07.com。
    /// </summary>
    [Fact]
    public async Task SendAsync_Sc3SendKey_PostsToSc3Endpoint()
    {
        const string sendKey = "sctp12345tAbCdEf";
        using var handler = new RecordingHandler();
        using var client = new HttpClient(handler);
        var notifier = new ServerChanNotifier(client, sendKey);

        await notifier.SendAsync(new BaseNotificationData { Message = "sc3 test" });

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://12345.push.ft07.com/send/sctp12345tAbCdEf.send", request.Url);
    }

    /// <summary>
    /// ServerChan Turbo (SCT) SendKey 应继续路由到 sctapi.ftqq.com。
    /// </summary>
    [Fact]
    public async Task SendAsync_TurboSendKey_PostsToTurboEndpoint()
    {
        const string sendKey = "SCT12345TAbCdEf";
        using var handler = new RecordingHandler();
        using var client = new HttpClient(handler);
        var notifier = new ServerChanNotifier(client, sendKey);

        await notifier.SendAsync(new BaseNotificationData { Message = "turbo test" });

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://sctapi.ftqq.com/SCT12345TAbCdEf.send", request.Url);
    }

    /// <summary>
    /// 非法的 scx- SendKey 必须明确抛出异常，绝不静默回退到 sctapi.ftqq.com，且不得在错误消息中泄露原始 Key。
    /// </summary>
    [Theory]
    [InlineData("scx-0-abc")]
    [InlineData("scx-01-abc")]
    [InlineData("scx-abc-def")]
    [InlineData("scx-1-")]
    [InlineData("scx-1")]
    [InlineData("scx-")]
    [InlineData("scx-123456789012345678901-abc")]
    [InlineData("scx-123-abc\ndef")]
    public async Task SendAsync_InvalidMaxSendKey_ThrowsWithoutFallbackOrKeyLeak(string invalidKey)
    {
        using var handler = new RecordingHandler();
        using var client = new HttpClient(handler);
        var notifier = new ServerChanNotifier(client, invalidKey);

        var exception = await Assert.ThrowsAsync<NotifierException>(() =>
            notifier.SendAsync(new BaseNotificationData { Message = "invalid max test" }));

        Assert.Empty(handler.Requests);
        Assert.DoesNotContain(invalidKey, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("sctapi.ftqq.com", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 非法的 sctp SendKey 必须明确抛出异常，绝不回退到 sctapi.ftqq.com，且不得泄露原始 Key。
    /// </summary>
    [Theory]
    [InlineData("sctpabc")]
    [InlineData("sctp12345")]
    [InlineData("sctptabc")]
    [InlineData("sctp")]
    public async Task SendAsync_InvalidSc3SendKey_ThrowsWithoutFallbackOrKeyLeak(string invalidKey)
    {
        using var handler = new RecordingHandler();
        using var client = new HttpClient(handler);
        var notifier = new ServerChanNotifier(client, invalidKey);

        var exception = await Assert.ThrowsAsync<NotifierException>(() =>
            notifier.SendAsync(new BaseNotificationData { Message = "invalid sc3 test" }));

        Assert.Empty(handler.Requests);
        Assert.DoesNotContain(invalidKey, exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 空字符串或仅含空白字符的 SendKey 应直接抛出异常而不发起网络请求。
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    public async Task SendAsync_EmptyOrWhitespaceSendKey_ThrowsNotifierException(string emptyKey)
    {
        using var handler = new RecordingHandler();
        using var client = new HttpClient(handler);
        var notifier = new ServerChanNotifier(client, emptyKey);

        await Assert.ThrowsAsync<NotifierException>(() =>
            notifier.SendAsync(new BaseNotificationData { Message = "empty key test" }));

        Assert.Empty(handler.Requests);
    }

    /// <summary>
    /// 服务端返回非成功状态码时应抛出异常，且错误消息中不得包含 SendKey。
    /// </summary>
    [Fact]
    public async Task SendAsync_HttpErrorStatus_ThrowsNotifierExceptionWithoutKeyLeak()
    {
        const string sendKey = "scx-12345-AbCdEfGhIjKlMnOpQrStUvWx";
        using var handler = new RecordingHandler { StatusCode = HttpStatusCode.InternalServerError };
        using var client = new HttpClient(handler);
        var notifier = new ServerChanNotifier(client, sendKey);

        var exception = await Assert.ThrowsAsync<NotifierException>(() =>
            notifier.SendAsync(new BaseNotificationData { Message = "http error test" }));

        Assert.Single(handler.Requests);
        Assert.Contains("InternalServerError", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(sendKey, exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 底层 HTTP 异常消息若包含 SendKey，包装为 NotifierException 时应脱敏避免凭据泄露。
    /// </summary>
    [Fact]
    public async Task SendAsync_TransportExceptionContainingSendKey_MasksKeyInNotifierException()
    {
        const string sendKey = "scx-12345-AbCdEfGhIjKlMnOpQrStUvWx";
        using var handler = new RecordingHandler
        {
            ExceptionToThrow = new HttpRequestException($"Request failed for https://12345.max.ft07.com/{sendKey}.send")
        };
        using var client = new HttpClient(handler);
        var notifier = new ServerChanNotifier(client, sendKey);

        var exception = await Assert.ThrowsAsync<NotifierException>(() =>
            notifier.SendAsync(new BaseNotificationData { Message = "transport error test" }));

        Assert.DoesNotContain(sendKey, exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 解析 application/x-www-form-urlencoded 表单负载以便逐字段断言。
    /// </summary>
    private static Dictionary<string, string> ParseFormUrlEncoded(string body)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in body.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            if (idx < 0)
            {
                result[Uri.UnescapeDataString(pair)] = string.Empty;
            }
            else
            {
                var key = Uri.UnescapeDataString(pair[..idx]);
                var value = Uri.UnescapeDataString(pair[(idx + 1)..]);
                result[key] = value;
            }
        }

        return result;
    }

    /// <summary>
    /// 拦截并记录实际发出的 HTTP 请求，避免测试过程中访问外部网络。
    /// </summary>
    private sealed class RecordingHandler : HttpMessageHandler
    {
        /// <summary>按发送顺序记录的请求列表。</summary>
        public List<CapturedRequest> Requests { get; } = [];

        /// <summary>模拟响应的 HTTP 状态码。</summary>
        public HttpStatusCode StatusCode { get; init; } = HttpStatusCode.OK;

        /// <summary>可选的底层传输异常，用于验证异常脱敏逻辑。</summary>
        public System.Exception? ExceptionToThrow { get; init; }

        /// <summary>记录请求信息并返回预设响应。</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new CapturedRequest
            {
                Method = request.Method,
                Url = request.RequestUri?.AbsoluteUri ?? string.Empty,
                MediaType = request.Content?.Headers.ContentType?.MediaType,
                CharSet = request.Content?.Headers.ContentType?.CharSet,
                Body = body
            });

            if (ExceptionToThrow != null)
            {
                throw ExceptionToThrow;
            }

            return new HttpResponseMessage(StatusCode)
            {
                Content = new StringContent("{\"code\":0,\"message\":\"\",\"data\":{}}", Encoding.UTF8, "application/json")
            };
        }
    }

    /// <summary>供测试断言使用的已捕获 HTTP 请求快照。</summary>
    private sealed class CapturedRequest
    {
        /// <summary>HTTP 请求方法。</summary>
        public HttpMethod Method { get; init; } = HttpMethod.Post;

        /// <summary>完整请求 URL。</summary>
        public string Url { get; init; } = string.Empty;

        /// <summary>请求体的媒体类型。</summary>
        public string? MediaType { get; init; }

        /// <summary>请求体的字符集。</summary>
        public string? CharSet { get; init; }

        /// <summary>原始请求体内容。</summary>
        public string? Body { get; init; }
    }
}
