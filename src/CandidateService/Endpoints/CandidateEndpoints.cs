// File: Endpoints/CandidateEndpoints.cs
// HTTP surface сервиса: здесь запросы преобразуются в вызовы хранилища, очереди и валидации.

/// <summary>
/// Регистрирует все HTTP endpoints сервиса кандидата.
/// </summary>
public static class CandidateEndpoints
{
    /// <summary>
    /// Подключает healthcheck, операции, submit и callback-квитанции к ASP.NET Core routing.
    /// </summary>
    /// <param name="app">Маршрутизатор приложения, в который добавляются endpoints.</param>
    /// <returns>Тот же маршрутизатор, чтобы вызов можно было цепочечно использовать при старте.</returns>
    public static IEndpointRouteBuilder MapCandidateEndpoints(this IEndpointRouteBuilder app)
    {
        // Healthcheck нужен compose/ручным проверкам; он не трогает БД и показывает, что Kestrel поднялся.
        app.MapGet("/health", () => Results.Ok(new { status = "OK" }));

        // Создает платежную операцию в локальном журнале. Повторный operationId не перезаписывает
        // существующую операцию, а возвращает 409.
        app.MapPost("/operations", async (
            CreateOperationRequest request,
            SqliteStore store,
            CancellationToken cancellationToken) =>
        {
            var validationError = RequestValidator.ValidateCreateOperation(request);
            if (validationError is not null)
            {
                return Results.BadRequest(new { error = validationError });
            }

            var result = await store.CreateOperationAsync(request, cancellationToken);
            return result.Created
                ? (IResult)Results.Created($"/operations/{Uri.EscapeDataString(result.Operation.OperationId)}", result.Operation)
                : Results.Conflict(new { error = "Operation already exists" });
        });

        // Фиксирует намерение отправить платеж. HTTP-вызов провайдера не выполняется в рамках
        // этой транзакции: сначала сохраняем PROCESSING, затем кладем operationId в очередь.
        app.MapPost("/operations/{id}/submit", async (
            string id,
            SqliteStore store,
            DispatchQueue queue,
            CancellationToken cancellationToken) =>
        {
            var result = await store.SubmitOperationAsync(id, cancellationToken);
            if (result.NotFound)
            {
                return Results.NotFound(new { error = "Operation not found" });
            }

            if (result.Operation.Status == OperationStatuses.Processing)
            {
                queue.Enqueue(id);
            }

            return result.Accepted
                ? (IResult)Results.Accepted($"/operations/{Uri.EscapeDataString(id)}", result.Operation)
                : Results.Ok(result.Operation);
        });

        // Callback endpoint для provider-simulator. Финальный статус операции устанавливается
        // только квитанцией, поэтому 202 от провайдера сам по себе операцию не завершает.
        app.MapPost("/receipts", async (
            ReceiptRequest request,
            SqliteStore store,
            CancellationToken cancellationToken) =>
        {
            var validationError = RequestValidator.ValidateReceipt(request);
            if (validationError is not null)
            {
                return Results.BadRequest(new { error = validationError });
            }

            var result = await store.ProcessReceiptAsync(request, cancellationToken);
            if (result == ReceiptProcessingResult.NotFound)
            {
                return Results.NotFound(new { error = "Operation not found" });
            }

            if (result == ReceiptProcessingResult.ProviderPaymentConflict)
            {
                return Results.Conflict(new { error = "Provider payment id does not match operation" });
            }

            return Results.NoContent();
        });

        // Возвращает текущее состояние операции по operationId.
        app.MapGet("/operations/{id}", async (
            string id,
            SqliteStore store,
            CancellationToken cancellationToken) =>
        {
            var operation = await store.GetOperationAsync(id, cancellationToken);
            return operation is null
                ? (IResult)Results.NotFound(new { error = "Operation not found" })
                : Results.Ok(operation);
        });

        // Возвращает упорядоченный журнал переходов статусов по операции.
        app.MapGet("/operations/{id}/events", async (
            string id,
            SqliteStore store,
            CancellationToken cancellationToken) =>
        {
            if (!await store.OperationExistsAsync(id, cancellationToken))
            {
                return Results.NotFound(new { error = "Operation not found" });
            }

            var events = await store.GetOperationEventsAsync(id, cancellationToken);
            return Results.Ok(events);
        });

        return app;
    }
}
