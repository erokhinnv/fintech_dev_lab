// Файл: Models/Requests.cs
// Входные DTO для публичных HTTP endpoints candidate-service.

/// <summary>
/// Запрос на создание локальной платежной операции.
/// </summary>
/// <param name="OperationId">Уникальный идентификатор операции на стороне клиента.</param>
/// <param name="Amount">Положительная сумма с максимум двумя знаками после точки.</param>
/// <param name="Currency">Валюта операции; принимается только RUB.</param>
/// <param name="Description">Необязательное описание платежа для клиента.</param>
public sealed record CreateOperationRequest(
    string OperationId,
    string Amount,
    string Currency,
    string? Description);

/// <summary>
/// Callback-квитанция от provider-simulator с финальным результатом платежа.
/// </summary>
/// <param name="ProviderPaymentId">Идентификатор платежа у провайдера.</param>
/// <param name="OperationId">Локальный идентификатор операции, к которой относится квитанция.</param>
/// <param name="Result">Финальный результат: COMPLETED или REJECTED.</param>
/// <param name="Message">Сообщение провайдера о результате платежа.</param>
/// <param name="OccurredAt">Время события на стороне провайдера.</param>
public sealed record ReceiptRequest(
    string ProviderPaymentId,
    string OperationId,
    string Result,
    string Message,
    DateTimeOffset OccurredAt);
