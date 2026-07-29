// Файл: Integration/CandidateEndpointsTests.cs
// Интеграционные тесты публичного HTTP API через ASP.NET Core TestServer.

using System.Net;
using System.Net.Http.Json;
using System.Text;

/// <summary>
/// Проверяет HTTP-статусы, тела ответов и сквозное поведение маршрутов.
/// </summary>
public sealed class CandidateEndpointsTests
{
    /// <summary>
    /// Проверяет, что healthcheck возвращает ожидаемое OK-тело ответа.
    /// </summary>
    [Fact]
    public async Task Health_ReturnsOk()
    {
        using var factory = new CandidateServiceWebAppFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"status\":\"OK\"", await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// Покрывает создание, повторное создание, чтение, submit, повторный submit и маршрут истории событий.
    /// </summary>
    [Fact]
    public async Task OperationLifecycle_WithoutDispatcher_ReturnsExpectedStatuses()
    {
        using var factory = new CandidateServiceWebAppFactory();
        using var client = factory.CreateClient();
        var request = new CreateOperationRequest("api-op-1", "15.75", "RUB", "API test");

        var create = await client.PostAsJsonAsync("/operations", request, JsonTestDefaults.Options);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        Assert.Equal("/operations/api-op-1", create.Headers.Location?.ToString());

        var createdOperation = await create.Content.ReadFromJsonAsync<OperationResponse>(JsonTestDefaults.Options);
        Assert.NotNull(createdOperation);
        Assert.Equal(OperationStatuses.Created, createdOperation.Status);

        var duplicate = await client.PostAsJsonAsync("/operations", request, JsonTestDefaults.Options);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var getCreated = await client.GetFromJsonAsync<OperationResponse>("/operations/api-op-1", JsonTestDefaults.Options);
        Assert.NotNull(getCreated);
        Assert.Equal(OperationStatuses.Created, getCreated.Status);

        var submit = await client.PostAsync("/operations/api-op-1/submit", content: null);
        Assert.Equal(HttpStatusCode.Accepted, submit.StatusCode);
        Assert.Equal("/operations/api-op-1", submit.Headers.Location?.ToString());

        var submittedOperation = await submit.Content.ReadFromJsonAsync<OperationResponse>(JsonTestDefaults.Options);
        Assert.NotNull(submittedOperation);
        Assert.Equal(OperationStatuses.Processing, submittedOperation.Status);

        var repeatedSubmit = await client.PostAsync("/operations/api-op-1/submit", content: null);
        Assert.Equal(HttpStatusCode.OK, repeatedSubmit.StatusCode);

        var events = await client.GetFromJsonAsync<OperationEventResponse[]>("/operations/api-op-1/events", JsonTestDefaults.Options);
        Assert.NotNull(events);
        Assert.Equal([OperationStatuses.Created, OperationStatuses.Processing], events.Select(item => item.Type));
    }

    /// <summary>
    /// Проверяет, что невалидные запросы создания операции отклоняются с 400 Bad Request.
    /// </summary>
    /// <param name="request">Невалидное тело запроса.</param>
    [Theory]
    [MemberData(nameof(InvalidCreateRequests))]
    public async Task CreateOperation_ReturnsBadRequestForInvalidBody(CreateOperationRequest request)
    {
        using var factory = new CandidateServiceWebAppFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/operations", request, JsonTestDefaults.Options);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    /// Проверяет 404 для чтения неизвестной операции, ее событий и submit-вызова.
    /// </summary>
    [Fact]
    public async Task MissingOperationEndpoints_ReturnNotFound()
    {
        using var factory = new CandidateServiceWebAppFactory();
        using var client = factory.CreateClient();

        var get = await client.GetAsync("/operations/missing");
        var events = await client.GetAsync("/operations/missing/events");
        var submit = await client.PostAsync("/operations/missing/submit", content: null);

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, events.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, submit.StatusCode);
    }

    /// <summary>
    /// Покрывает финализацию квитанцией, дубли квитанций, поздние противоположные квитанции и конфликт платежа провайдера.
    /// </summary>
    [Fact]
    public async Task Receipts_FinalizeIdempotentlyAndProtectProviderPaymentId()
    {
        using var factory = new CandidateServiceWebAppFactory();
        using var client = factory.CreateClient();

        await client.PostAsJsonAsync(
            "/operations",
            new CreateOperationRequest("api-receipt-1", "20.00", "RUB", null),
            JsonTestDefaults.Options);

        var completedReceipt = new ReceiptRequest(
            "provider-1",
            "api-receipt-1",
            OperationStatuses.Completed,
            "paid",
            DateTimeOffset.UtcNow);

        var firstReceipt = await client.PostAsJsonAsync("/receipts", completedReceipt, JsonTestDefaults.Options);
        var duplicateReceipt = await client.PostAsJsonAsync("/receipts", completedReceipt, JsonTestDefaults.Options);
        var lateRejectedReceipt = await client.PostAsJsonAsync(
            "/receipts",
            completedReceipt with
            {
                Result = OperationStatuses.Rejected,
                Message = "late reject"
            },
            JsonTestDefaults.Options);
        var conflictingProviderReceipt = await client.PostAsJsonAsync(
            "/receipts",
            completedReceipt with
            {
                ProviderPaymentId = "provider-2"
            },
            JsonTestDefaults.Options);

        Assert.Equal(HttpStatusCode.NoContent, firstReceipt.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, duplicateReceipt.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, lateRejectedReceipt.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, conflictingProviderReceipt.StatusCode);

        var operation = await client.GetFromJsonAsync<OperationResponse>("/operations/api-receipt-1", JsonTestDefaults.Options);
        Assert.NotNull(operation);
        Assert.Equal(OperationStatuses.Completed, operation.Status);
        Assert.Equal("provider-1", operation.ProviderPaymentId);

        var events = await client.GetFromJsonAsync<OperationEventResponse[]>("/operations/api-receipt-1/events", JsonTestDefaults.Options);
        Assert.NotNull(events);
        Assert.Equal([OperationStatuses.Created, OperationStatuses.Completed, "RECEIPT_IGNORED"], events.Select(item => item.Type));
    }

    /// <summary>
    /// Проверяет, что невалидное тело квитанции отклоняется до обращения к слою хранения.
    /// </summary>
    /// <param name="receipt">Невалидное тело запроса квитанции.</param>
    [Theory]
    [MemberData(nameof(InvalidReceiptRequests))]
    public async Task Receipts_ReturnBadRequestForInvalidBody(ReceiptRequest receipt)
    {
        using var factory = new CandidateServiceWebAppFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/receipts", receipt, JsonTestDefaults.Options);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    /// Проверяет, что реальный JSON callback с null или отсутствующими обязательными полями отклоняется с 400 Bad Request.
    /// </summary>
    /// <param name="json">Сырое тело запроса POST /receipts.</param>
    [Theory]
    [MemberData(nameof(InvalidReceiptJsonBodies))]
    public async Task Receipts_ReturnBadRequestForInvalidRawJsonBody(string json)
    {
        using var factory = new CandidateServiceWebAppFactory();
        using var client = factory.CreateClient();
        using var content = new StringContent(json, Encoding.UTF8, "application/json");

        var response = await client.PostAsync("/receipts", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    /// Проверяет 404, когда валидная квитанция ссылается на неизвестную операцию.
    /// </summary>
    [Fact]
    public async Task Receipts_ReturnNotFoundForUnknownOperation()
    {
        using var factory = new CandidateServiceWebAppFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/receipts",
            new ReceiptRequest("provider-1", "missing", OperationStatuses.Completed, "paid", DateTimeOffset.UtcNow),
            JsonTestDefaults.Options);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>
    /// Запускает API с включенным PaymentDispatcher и проверяет отправку в заглушечный провайдер.
    /// </summary>
    [Fact]
    public async Task Submit_WithDispatcherEnabled_SendsPaymentToProviderAndStoresPaymentId()
    {
        using var factory = new CandidateServiceWebAppFactory(enableDispatcher: true);
        factory.ProviderHandler.EnqueueJsonResponse(
            HttpStatusCode.Accepted,
            new ProviderPaymentResponse("provider-dispatched", "ACCEPTED"));
        using var client = factory.CreateClient();

        await client.PostAsJsonAsync(
            "/operations",
            new CreateOperationRequest("api-dispatch-1", "33.30", "RUB", "dispatch"),
            JsonTestDefaults.Options);

        var submit = await client.PostAsync("/operations/api-dispatch-1/submit", content: null);

        Assert.Equal(HttpStatusCode.Accepted, submit.StatusCode);
        Assert.True(await factory.ProviderHandler.WaitForRequestCountAsync(1, TimeSpan.FromSeconds(5)));

        var request = Assert.Single(factory.ProviderHandler.Requests);
        Assert.Equal("http://provider.test/payments", request.RequestUri?.ToString());
        Assert.Equal(["api-dispatch-1"], request.Headers["Idempotency-Key"]);

        var operation = await WaitForOperationAsync(client, "api-dispatch-1", item => item.ProviderPaymentId == "provider-dispatched");
        Assert.Equal(OperationStatuses.Processing, operation.Status);
        Assert.Equal("provider-dispatched", operation.ProviderPaymentId);
    }

    /// <summary>
    /// Проверяет, что операция остается PROCESSING, если диспетчер получил неуспешный ответ провайдера.
    /// </summary>
    [Fact]
    public async Task Submit_WithDispatcherEnabledAndProviderFailure_LeavesOperationProcessing()
    {
        using var factory = new CandidateServiceWebAppFactory(enableDispatcher: true);
        factory.ProviderHandler.EnqueueJsonResponse(HttpStatusCode.BadRequest, new { error = "invalid" });
        using var client = factory.CreateClient();

        await client.PostAsJsonAsync(
            "/operations",
            new CreateOperationRequest("api-dispatch-fail", "44.40", "RUB", "dispatch failure"),
            JsonTestDefaults.Options);

        var submit = await client.PostAsync("/operations/api-dispatch-fail/submit", content: null);

        Assert.Equal(HttpStatusCode.Accepted, submit.StatusCode);
        Assert.True(await factory.ProviderHandler.WaitForRequestCountAsync(1, TimeSpan.FromSeconds(5)));

        var operation = await client.GetFromJsonAsync<OperationResponse>(
            "/operations/api-dispatch-fail",
            JsonTestDefaults.Options);

        Assert.NotNull(operation);
        Assert.Equal(OperationStatuses.Processing, operation.Status);
        Assert.Null(operation.ProviderPaymentId);
    }

    /// <summary>
    /// Возвращает невалидные запросы создания операции для HTTP-тестов валидации.
    /// </summary>
    /// <returns>Невалидные варианты запроса.</returns>
    public static IEnumerable<object[]> InvalidCreateRequests()
    {
        yield return [new CreateOperationRequest("", "10.00", "RUB", null)];
        yield return [new CreateOperationRequest("api-invalid", "0.00", "RUB", null)];
        yield return [new CreateOperationRequest("api-invalid", "10.00", "USD", null)];
    }

    /// <summary>
    /// Возвращает невалидные запросы квитанций для HTTP-тестов валидации.
    /// </summary>
    /// <returns>Невалидные варианты квитанций.</returns>
    public static IEnumerable<object[]> InvalidReceiptRequests()
    {
        yield return [new ReceiptRequest("", "api-op", OperationStatuses.Completed, "message", DateTimeOffset.UtcNow)];
        yield return [new ReceiptRequest("provider-1", "", OperationStatuses.Completed, "message", DateTimeOffset.UtcNow)];
        yield return [new ReceiptRequest("provider-1", "api-op", OperationStatuses.Processing, "message", DateTimeOffset.UtcNow)];
        yield return [new ReceiptRequest("provider-1", "api-op", OperationStatuses.Completed, "", DateTimeOffset.UtcNow)];
        yield return [new ReceiptRequest("provider-1", "api-op", OperationStatuses.Completed, "message", default)];
    }

    /// <summary>
    /// Возвращает JSON-варианты callback-а с null или отсутствующими обязательными полями провайдера.
    /// </summary>
    /// <returns>Невалидные JSON-тела POST /receipts.</returns>
    public static IEnumerable<object[]> InvalidReceiptJsonBodies()
    {
        yield return ["""
            {
              "providerPaymentId": "provider-1",
              "operationId": "api-op",
              "result": "COMPLETED",
              "message": null,
              "occurredAt": "2026-07-29T12:30:45Z"
            }
            """];
        yield return ["""
            {
              "providerPaymentId": "provider-1",
              "operationId": "api-op",
              "result": "COMPLETED",
              "occurredAt": "2026-07-29T12:30:45Z"
            }
            """];
        yield return ["""
            {
              "providerPaymentId": "provider-1",
              "operationId": "api-op",
              "result": "COMPLETED",
              "message": "paid",
              "occurredAt": null
            }
            """];
        yield return ["""
            {
              "providerPaymentId": "provider-1",
              "operationId": "api-op",
              "result": "COMPLETED",
              "message": "paid"
            }
            """];
    }

    /// <summary>
    /// Опросом ждет, пока операция удовлетворит условию или истечет timeout.
    /// </summary>
    /// <param name="client">HTTP-клиент для приложения в памяти.</param>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="predicate">Ожидаемое условие для операции.</param>
    /// <returns>Операция, которая удовлетворила условию.</returns>
    private static async Task<OperationResponse> WaitForOperationAsync(
        HttpClient client,
        string operationId,
        Func<OperationResponse, bool> predicate)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
        OperationResponse? lastOperation = null;

        while (DateTimeOffset.UtcNow < deadline)
        {
            lastOperation = await client.GetFromJsonAsync<OperationResponse>(
                $"/operations/{operationId}",
                JsonTestDefaults.Options);

            if (lastOperation is not null && predicate(lastOperation))
            {
                return lastOperation;
            }

            await Task.Delay(50);
        }

        Assert.Fail($"Operation {operationId} did not reach the expected state. Last status: {lastOperation?.Status}");
        throw new InvalidOperationException("Unreachable after Assert.Fail.");
    }
}
