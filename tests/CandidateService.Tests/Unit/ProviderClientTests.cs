// Файл: Unit/ProviderClientTests.cs
// Модульные тесты поведения HTTP-протокола провайдера.

using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;

/// <summary>
/// Проверяет форму запроса ProviderClient, правила повторных попыток и обработку ответов.
/// </summary>
public sealed class ProviderClientTests
{
    /// <summary>
    /// Проверяет отправку платежного запроса с заголовками идемпотентности и корреляции.
    /// </summary>
    [Fact]
    public async Task SendPaymentAsync_SendsExpectedRequestAndReturnsProviderPaymentId()
    {
        var handler = new RecordingHttpMessageHandler();
        handler.EnqueueJsonResponse(HttpStatusCode.Accepted, new ProviderPaymentResponse("provider-123", "ACCEPTED"));
        var client = CreateProviderClient(handler);
        var operation = CreateProcessingOperation("op-provider");

        var response = await client.SendPaymentAsync(operation, CancellationToken.None);

        Assert.NotNull(response);
        Assert.Equal("provider-123", response.ProviderPaymentId);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://provider.test/payments", request.RequestUri?.ToString());
        Assert.Equal(["op-provider"], request.Headers["Idempotency-Key"]);
        Assert.Equal(["op-provider"], request.Headers["X-Correlation-ID"]);

        using var document = JsonDocument.Parse(request.Body!);
        Assert.Equal("op-provider", document.RootElement.GetProperty("operationId").GetString());
        Assert.Equal("42.50", document.RootElement.GetProperty("amount").GetString());
        Assert.Equal("RUB", document.RootElement.GetProperty("currency").GetString());
    }

    /// <summary>
    /// Проверяет повторную попытку при временной ошибке провайдера и возврат успешного ответа после повтора.
    /// </summary>
    [Fact]
    public async Task SendPaymentAsync_RetriesTransientFailure()
    {
        var handler = new RecordingHttpMessageHandler();
        handler.EnqueueJsonResponse(HttpStatusCode.ServiceUnavailable);
        handler.EnqueueJsonResponse(HttpStatusCode.Accepted, new ProviderPaymentResponse("provider-after-retry", "ACCEPTED"));
        var client = CreateProviderClient(handler);

        var response = await client.SendPaymentAsync(CreateProcessingOperation("op-retry"), CancellationToken.None);

        Assert.NotNull(response);
        Assert.Equal("provider-after-retry", response.ProviderPaymentId);
        Assert.Equal(2, handler.RequestCount);
    }

    /// <summary>
    /// Проверяет повторную попытку при сетевых исключениях нижележащего HTTP-транспорта.
    /// </summary>
    [Fact]
    public async Task SendPaymentAsync_RetriesHttpRequestException()
    {
        var handler = new RecordingHttpMessageHandler();
        handler.EnqueueResponse(_ => throw new HttpRequestException("temporary network failure"));
        handler.EnqueueJsonResponse(HttpStatusCode.Accepted, new ProviderPaymentResponse("provider-after-exception", "ACCEPTED"));
        var client = CreateProviderClient(handler);

        var response = await client.SendPaymentAsync(CreateProcessingOperation("op-network"), CancellationToken.None);

        Assert.NotNull(response);
        Assert.Equal("provider-after-exception", response.ProviderPaymentId);
        Assert.Equal(2, handler.RequestCount);
    }

    /// <summary>
    /// Проверяет, что операция остается для последующего сканирования, если все повторные попытки при временных ошибках исчерпаны.
    /// </summary>
    [Fact]
    public async Task SendPaymentAsync_ReturnsNullAfterTransientAttemptsAreExhausted()
    {
        var handler = new RecordingHttpMessageHandler();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            handler.EnqueueJsonResponse(HttpStatusCode.InternalServerError);
        }

        var client = CreateProviderClient(handler);

        var response = await client.SendPaymentAsync(CreateProcessingOperation("op-exhausted"), CancellationToken.None);

        Assert.Null(response);
        Assert.Equal(5, handler.RequestCount);
    }

    /// <summary>
    /// Проверяет, что постоянные ошибки провайдера, например 400 Bad Request, не повторяются.
    /// </summary>
    [Fact]
    public async Task SendPaymentAsync_DoesNotRetryNonTransientFailure()
    {
        var handler = new RecordingHttpMessageHandler();
        handler.EnqueueJsonResponse(HttpStatusCode.BadRequest, new { error = "invalid" });
        var client = CreateProviderClient(handler);

        var response = await client.SendPaymentAsync(CreateProcessingOperation("op-bad"), CancellationToken.None);

        Assert.Null(response);
        Assert.Equal(1, handler.RequestCount);
    }

    /// <summary>
    /// Проверяет, что 202 без providerPaymentId не считается принятым для локального сохранения.
    /// </summary>
    [Fact]
    public async Task SendPaymentAsync_ReturnsNullWhenAcceptedResponseHasNoPaymentId()
    {
        var handler = new RecordingHttpMessageHandler();
        handler.EnqueueJsonResponse(HttpStatusCode.Accepted, new { status = "ACCEPTED" });
        var client = CreateProviderClient(handler);

        var response = await client.SendPaymentAsync(CreateProcessingOperation("op-empty"), CancellationToken.None);

        Assert.Null(response);
        Assert.Equal(1, handler.RequestCount);
    }

    /// <summary>
    /// Проверяет, что пустой providerPaymentId обрабатывается так же, как отсутствующий.
    /// </summary>
    [Fact]
    public async Task SendPaymentAsync_ReturnsNullWhenAcceptedResponseHasEmptyPaymentId()
    {
        var handler = new RecordingHttpMessageHandler();
        handler.EnqueueJsonResponse(HttpStatusCode.Accepted, new ProviderPaymentResponse("", "ACCEPTED"));
        var client = CreateProviderClient(handler);

        var response = await client.SendPaymentAsync(CreateProcessingOperation("op-empty-id"), CancellationToken.None);

        Assert.Null(response);
        Assert.Equal(1, handler.RequestCount);
    }

    /// <summary>
    /// Проверяет, что отмена вызывающей стороны пробрасывается наружу, а не маскируется под ошибку провайдера для повторной попытки.
    /// </summary>
    [Fact]
    public async Task SendPaymentAsync_PropagatesCallerCancellation()
    {
        var handler = new RecordingHttpMessageHandler();
        handler.EnqueueResponse(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var client = CreateProviderClient(handler);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAsync<TaskCanceledException>(() =>
            client.SendPaymentAsync(CreateProcessingOperation("op-cancel"), cancellation.Token));
    }

    /// <summary>
    /// Создает ProviderClient с заглушечным HTTP-транспортом.
    /// </summary>
    /// <param name="handler">Заглушечный HTTP-обработчик.</param>
    /// <returns>Тестируемый клиент провайдера.</returns>
    private static ProviderClient CreateProviderClient(HttpMessageHandler handler)
    {
        return new ProviderClient(
            new HttpClient(handler)
            {
                BaseAddress = new Uri("http://provider.test/")
            },
            NullLogger<ProviderClient>.Instance);
    }

    /// <summary>
    /// Создает тестовую операцию в статусе PROCESSING для тестов провайдера.
    /// </summary>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <returns>Ответ операции в статусе PROCESSING.</returns>
    private static OperationResponse CreateProcessingOperation(string operationId)
    {
        return new OperationResponse(
            operationId,
            "42.50",
            "RUB",
            "Provider test",
            OperationStatuses.Processing,
            ProviderPaymentId: null);
    }
}
