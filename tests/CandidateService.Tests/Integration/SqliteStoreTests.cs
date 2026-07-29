// Файл: Integration/SqliteStoreTests.cs
// Интеграционные тесты SqliteStore на настоящем SQLite-файле.

using System.Globalization;
using Microsoft.Data.Sqlite;

/// <summary>
/// Проверяет слой хранения, идемпотентность и переходы статусов, реализованные в SqliteStore.
/// </summary>
public sealed class SqliteStoreTests
{
    /// <summary>
    /// Проверяет создание операции в статусе CREATED и запись первого события истории.
    /// </summary>
    [Fact]
    public async Task CreateOperationAsync_CreatesOperationAndInitialEvent()
    {
        using var fixture = await SqliteStoreFixture.CreateAsync();

        var result = await fixture.Store.CreateOperationAsync(CreateRequest("op-create"), CancellationToken.None);

        Assert.True(result.Created);
        Assert.Equal("op-create", result.Operation.OperationId);
        Assert.Equal("10.50", result.Operation.Amount);
        Assert.Equal("RUB", result.Operation.Currency);
        Assert.Equal(OperationStatuses.Created, result.Operation.Status);
        Assert.Null(result.Operation.ProviderPaymentId);

        var events = await fixture.Store.GetOperationEventsAsync("op-create", CancellationToken.None);
        var created = Assert.Single(events);
        Assert.Equal(1, created.EventId);
        Assert.Equal(OperationStatuses.Created, created.Type);
        Assert.Null(created.FromStatus);
        Assert.Equal(OperationStatuses.Created, created.ToStatus);
    }

    /// <summary>
    /// Проверяет, что duplicate operationId не меняет уже существующую операцию.
    /// </summary>
    [Fact]
    public async Task CreateOperationAsync_DuplicateReturnsExistingOperation()
    {
        using var fixture = await SqliteStoreFixture.CreateAsync();
        await fixture.Store.CreateOperationAsync(CreateRequest("op-dup", amount: "10.00"), CancellationToken.None);

        var duplicate = await fixture.Store.CreateOperationAsync(CreateRequest("op-dup", amount: "20.00"), CancellationToken.None);

        Assert.False(duplicate.Created);
        Assert.Equal("10.00", duplicate.Operation.Amount);

        var events = await fixture.Store.GetOperationEventsAsync("op-dup", CancellationToken.None);
        Assert.Single(events);
    }

    /// <summary>
    /// Проверяет однократный переход операции в PROCESSING и идемпотентность последующих submit-вызовов.
    /// </summary>
    [Fact]
    public async Task SubmitOperationAsync_IsIdempotent()
    {
        using var fixture = await SqliteStoreFixture.CreateAsync();
        await fixture.Store.CreateOperationAsync(CreateRequest("op-submit"), CancellationToken.None);

        var firstSubmit = await fixture.Store.SubmitOperationAsync("op-submit", CancellationToken.None);
        var secondSubmit = await fixture.Store.SubmitOperationAsync("op-submit", CancellationToken.None);

        Assert.True(firstSubmit.Accepted);
        Assert.False(firstSubmit.NotFound);
        Assert.Equal(OperationStatuses.Processing, firstSubmit.Operation.Status);

        Assert.False(secondSubmit.Accepted);
        Assert.False(secondSubmit.NotFound);
        Assert.Equal(OperationStatuses.Processing, secondSubmit.Operation.Status);

        var events = await fixture.Store.GetOperationEventsAsync("op-submit", CancellationToken.None);
        Assert.Equal([OperationStatuses.Created, OperationStatuses.Processing], events.Select(item => item.Type));
    }

    /// <summary>
    /// Проверяет NotFound для submit-вызова по неизвестному идентификатору операции.
    /// </summary>
    [Fact]
    public async Task SubmitOperationAsync_ReturnsNotFoundForMissingOperation()
    {
        using var fixture = await SqliteStoreFixture.CreateAsync();

        var result = await fixture.Store.SubmitOperationAsync("missing", CancellationToken.None);

        Assert.True(result.NotFound);
        Assert.False(result.Accepted);
        Assert.Equal("missing", result.Operation.OperationId);
    }

    /// <summary>
    /// Проверяет, что прямое чтение неизвестной операции возвращает null.
    /// </summary>
    [Fact]
    public async Task GetOperationAsync_ReturnsNullForMissingOperation()
    {
        using var fixture = await SqliteStoreFixture.CreateAsync();

        var operation = await fixture.Store.GetOperationAsync("missing", CancellationToken.None);

        Assert.Null(operation);
    }

    /// <summary>
    /// Проверяет быстрый запрос OperationExistsAsync на существующие и отсутствующие операции.
    /// </summary>
    [Fact]
    public async Task OperationExistsAsync_ReturnsTrueOnlyForExistingOperations()
    {
        using var fixture = await SqliteStoreFixture.CreateAsync();
        await fixture.Store.CreateOperationAsync(CreateRequest("op-exists"), CancellationToken.None);

        Assert.True(await fixture.Store.OperationExistsAsync("op-exists", CancellationToken.None));
        Assert.False(await fixture.Store.OperationExistsAsync("missing", CancellationToken.None));
    }

    /// <summary>
    /// Проверяет, что только один конкурентный submit создает переход CREATED -> PROCESSING.
    /// </summary>
    [Fact]
    public async Task SubmitOperationAsync_AllowsOnlyOneConcurrentAcceptedTransition()
    {
        using var fixture = await SqliteStoreFixture.CreateAsync();
        await fixture.Store.CreateOperationAsync(CreateRequest("op-concurrent"), CancellationToken.None);

        var tasks = Enumerable.Range(0, 6)
            .Select(_ => fixture.Store.SubmitOperationAsync("op-concurrent", CancellationToken.None));

        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, results.Count(result => result.Accepted));
        Assert.All(results, result => Assert.Equal(OperationStatuses.Processing, result.Operation.Status));

        var events = await fixture.Store.GetOperationEventsAsync("op-concurrent", CancellationToken.None);
        Assert.Equal(2, events.Count);
        Assert.Equal(OperationStatuses.Processing, events[1].Type);
    }

    /// <summary>
    /// Проверяет сохранение providerPaymentId от провайдера без финализации операции.
    /// </summary>
    [Fact]
    public async Task SaveProviderAcceptedAsync_LinksProviderPaymentWithoutFinalizingOperation()
    {
        using var fixture = await SqliteStoreFixture.CreateAsync();
        await fixture.Store.CreateOperationAsync(CreateRequest("op-provider"), CancellationToken.None);
        await fixture.Store.SubmitOperationAsync("op-provider", CancellationToken.None);

        await fixture.Store.SaveProviderAcceptedAsync("op-provider", "provider-1", CancellationToken.None);

        var operation = await fixture.Store.GetOperationAsync("op-provider", CancellationToken.None);
        Assert.NotNull(operation);
        Assert.Equal(OperationStatuses.Processing, operation.Status);
        Assert.Equal("provider-1", operation.ProviderPaymentId);
    }

    /// <summary>
    /// Проверяет, что уже связанный providerPaymentId не перезаписывается конфликтующим значением.
    /// </summary>
    [Fact]
    public async Task SaveProviderAcceptedAsync_DoesNotOverwriteDifferentProviderPaymentId()
    {
        using var fixture = await SqliteStoreFixture.CreateAsync();
        await fixture.Store.CreateOperationAsync(CreateRequest("op-provider-conflict"), CancellationToken.None);
        await fixture.Store.SaveProviderAcceptedAsync("op-provider-conflict", "provider-1", CancellationToken.None);

        await fixture.Store.SaveProviderAcceptedAsync("op-provider-conflict", "provider-2", CancellationToken.None);

        var operation = await fixture.Store.GetOperationAsync("op-provider-conflict", CancellationToken.None);
        Assert.NotNull(operation);
        Assert.Equal("provider-1", operation.ProviderPaymentId);
    }

    /// <summary>
    /// Проверяет, что список для отправки провайдеру содержит только операции в PROCESSING.
    /// </summary>
    [Fact]
    public async Task ListProcessingOperationIdsAsync_ReturnsOnlyProcessingOperations()
    {
        using var fixture = await SqliteStoreFixture.CreateAsync();
        await fixture.Store.CreateOperationAsync(CreateRequest("op-created"), CancellationToken.None);
        await fixture.Store.CreateOperationAsync(CreateRequest("op-processing"), CancellationToken.None);
        await fixture.Store.SubmitOperationAsync("op-processing", CancellationToken.None);

        var operationIds = await fixture.Store.ListProcessingOperationIdsAsync(CancellationToken.None);

        Assert.Equal(["op-processing"], operationIds);
    }

    /// <summary>
    /// Проверяет финализацию PROCESSING-операции через COMPLETED-квитанцию от провайдера.
    /// </summary>
    [Fact]
    public async Task ProcessReceiptAsync_CompletedReceiptFinalizesOperation()
    {
        using var fixture = await SqliteStoreFixture.CreateAsync();
        await fixture.Store.CreateOperationAsync(CreateRequest("op-complete"), CancellationToken.None);
        await fixture.Store.SubmitOperationAsync("op-complete", CancellationToken.None);

        var result = await fixture.Store.ProcessReceiptAsync(
            CreateReceipt("op-complete", "provider-1", OperationStatuses.Completed, "paid"),
            CancellationToken.None);

        Assert.Equal(ReceiptProcessingResult.Accepted, result);

        var operation = await fixture.Store.GetOperationAsync("op-complete", CancellationToken.None);
        Assert.NotNull(operation);
        Assert.Equal(OperationStatuses.Completed, operation.Status);
        Assert.Equal("provider-1", operation.ProviderPaymentId);

        var events = await fixture.Store.GetOperationEventsAsync("op-complete", CancellationToken.None);
        Assert.Equal([OperationStatuses.Created, OperationStatuses.Processing, OperationStatuses.Completed], events.Select(item => item.Type));
        Assert.Equal("paid", events[^1].Message);
    }

    /// <summary>
    /// Проверяет финализацию операции в REJECTED, когда провайдер сообщает об отказе платежа.
    /// </summary>
    /// <summary>
    /// Проверяет, что receipt_occurred_at сохраняет время события провайдера, а не текущее время сервиса или SQLite.
    /// </summary>
    [Fact]
    public async Task ProcessReceiptAsync_StoresProviderOccurredAtFromReceipt()
    {
        using var fixture = await SqliteStoreFixture.CreateAsync();
        await fixture.Store.CreateOperationAsync(CreateRequest("op-receipt-time"), CancellationToken.None);

        var providerOccurredAt = new DateTimeOffset(2026, 7, 29, 12, 30, 45, 123, TimeSpan.FromHours(3));
        var receipt = new ReceiptRequest(
            "provider-time",
            "op-receipt-time",
            OperationStatuses.Completed,
            "paid",
            providerOccurredAt);

        var result = await fixture.Store.ProcessReceiptAsync(receipt, CancellationToken.None);

        Assert.Equal(ReceiptProcessingResult.Accepted, result);

        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = fixture.DatabasePath
        }.ToString());
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT receipt_occurred_at
            FROM receipts
            WHERE operation_id = @operation_id;
            """;
        command.Parameters.AddWithValue("@operation_id", "op-receipt-time");

        var storedOccurredAt = await command.ExecuteScalarAsync(CancellationToken.None);

        Assert.Equal(providerOccurredAt.ToString("O", CultureInfo.InvariantCulture), storedOccurredAt);
    }

    /// <summary>
    /// Проверяет финализацию операции в REJECTED, когда провайдер сообщает об отказе платежа.
    /// </summary>
    [Fact]
    public async Task ProcessReceiptAsync_RejectedReceiptFinalizesOperation()
    {
        using var fixture = await SqliteStoreFixture.CreateAsync();
        await fixture.Store.CreateOperationAsync(CreateRequest("op-reject"), CancellationToken.None);
        await fixture.Store.SubmitOperationAsync("op-reject", CancellationToken.None);

        var result = await fixture.Store.ProcessReceiptAsync(
            CreateReceipt("op-reject", "provider-1", OperationStatuses.Rejected, "declined"),
            CancellationToken.None);

        Assert.Equal(ReceiptProcessingResult.Accepted, result);

        var operation = await fixture.Store.GetOperationAsync("op-reject", CancellationToken.None);
        Assert.NotNull(operation);
        Assert.Equal(OperationStatuses.Rejected, operation.Status);

        var events = await fixture.Store.GetOperationEventsAsync("op-reject", CancellationToken.None);
        Assert.Equal(OperationStatuses.Rejected, events[^1].Type);
        Assert.Equal("declined", events[^1].Message);
    }

    /// <summary>
    /// Проверяет идемпотентность повторной доставки той же квитанции без создания нового события.
    /// </summary>
    [Fact]
    public async Task ProcessReceiptAsync_DuplicateReceiptIsIdempotent()
    {
        using var fixture = await SqliteStoreFixture.CreateAsync();
        await fixture.Store.CreateOperationAsync(CreateRequest("op-receipt-dup"), CancellationToken.None);
        var receipt = CreateReceipt("op-receipt-dup", "provider-1", OperationStatuses.Completed, "paid");

        var first = await fixture.Store.ProcessReceiptAsync(receipt, CancellationToken.None);
        var second = await fixture.Store.ProcessReceiptAsync(receipt, CancellationToken.None);

        Assert.Equal(ReceiptProcessingResult.Accepted, first);
        Assert.Equal(ReceiptProcessingResult.Accepted, second);

        var events = await fixture.Store.GetOperationEventsAsync("op-receipt-dup", CancellationToken.None);
        Assert.Equal([OperationStatuses.Created, OperationStatuses.Completed], events.Select(item => item.Type));
    }

    /// <summary>
    /// Проверяет, что первый финальный статус сохраняется, а поздняя противоположная квитанция пишется как ignored.
    /// </summary>
    [Fact]
    public async Task ProcessReceiptAsync_LateOppositeReceiptDoesNotChangeFinalStatus()
    {
        using var fixture = await SqliteStoreFixture.CreateAsync();
        await fixture.Store.CreateOperationAsync(CreateRequest("op-late"), CancellationToken.None);
        await fixture.Store.ProcessReceiptAsync(
            CreateReceipt("op-late", "provider-1", OperationStatuses.Completed, "paid"),
            CancellationToken.None);

        var late = await fixture.Store.ProcessReceiptAsync(
            CreateReceipt("op-late", "provider-1", OperationStatuses.Rejected, "too late"),
            CancellationToken.None);

        Assert.Equal(ReceiptProcessingResult.Accepted, late);

        var operation = await fixture.Store.GetOperationAsync("op-late", CancellationToken.None);
        Assert.NotNull(operation);
        Assert.Equal(OperationStatuses.Completed, operation.Status);

        var events = await fixture.Store.GetOperationEventsAsync("op-late", CancellationToken.None);
        Assert.Equal("RECEIPT_IGNORED", events[^1].Type);
        Assert.Equal(OperationStatuses.Completed, events[^1].ToStatus);
    }

    /// <summary>
    /// Проверяет конфликт квитанции, которая ссылается на другой платеж провайдера после связывания операции.
    /// </summary>
    [Fact]
    public async Task ProcessReceiptAsync_ReturnsConflictForDifferentProviderPaymentId()
    {
        using var fixture = await SqliteStoreFixture.CreateAsync();
        await fixture.Store.CreateOperationAsync(CreateRequest("op-conflict"), CancellationToken.None);
        await fixture.Store.SaveProviderAcceptedAsync("op-conflict", "provider-1", CancellationToken.None);

        var result = await fixture.Store.ProcessReceiptAsync(
            CreateReceipt("op-conflict", "provider-2", OperationStatuses.Completed, "paid"),
            CancellationToken.None);

        Assert.Equal(ReceiptProcessingResult.ProviderPaymentConflict, result);
    }

    /// <summary>
    /// Проверяет NotFound, когда квитанция ссылается на неизвестную операцию.
    /// </summary>
    [Fact]
    public async Task ProcessReceiptAsync_ReturnsNotFoundForMissingOperation()
    {
        using var fixture = await SqliteStoreFixture.CreateAsync();

        var result = await fixture.Store.ProcessReceiptAsync(
            CreateReceipt("missing", "provider-1", OperationStatuses.Completed, "paid"),
            CancellationToken.None);

        Assert.Equal(ReceiptProcessingResult.NotFound, result);
    }

    /// <summary>
    /// Создает валидный запрос операции для тестов хранилища.
    /// </summary>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="amount">Сумма платежа.</param>
    /// <returns>Запрос создания операции.</returns>
    private static CreateOperationRequest CreateRequest(string operationId, string amount = "10.50")
    {
        return new CreateOperationRequest(operationId, amount, "RUB", "Test payment");
    }

    /// <summary>
    /// Создает запрос квитанции провайдера для тестов хранилища.
    /// </summary>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="providerPaymentId">Идентификатор платежа у провайдера.</param>
    /// <param name="result">Финальный результат платежа.</param>
    /// <param name="message">Сообщение провайдера.</param>
    /// <returns>Запрос квитанции.</returns>
    private static ReceiptRequest CreateReceipt(
        string operationId,
        string providerPaymentId,
        string result,
        string message)
    {
        return new ReceiptRequest(providerPaymentId, operationId, result, message, DateTimeOffset.UtcNow);
    }
}
