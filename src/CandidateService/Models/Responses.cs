// File: Models/Responses.cs
// DTO, которые сервис возвращает клиентам или читает из ответа provider-simulator.

/// <summary>
/// Текущее состояние платежной операции, возвращаемое через API.
/// </summary>
/// <param name="OperationId">Уникальный идентификатор операции.</param>
/// <param name="Amount">Сумма операции.</param>
/// <param name="Currency">Валюта операции.</param>
/// <param name="Description">Описание операции, если оно было передано при создании.</param>
/// <param name="Status">Текущий статус из OperationStatuses.</param>
/// <param name="ProviderPaymentId">Идентификатор платежа у провайдера, если он уже известен.</param>
public sealed record OperationResponse(
    string OperationId,
    string Amount,
    string Currency,
    string? Description,
    string Status,
    string? ProviderPaymentId)
{
    /// <summary>
    /// Создает техническую пустую модель для внутренних результатов, когда операция не найдена.
    /// </summary>
    /// <param name="operationId">Идентификатор операции, который запрашивал клиент.</param>
    /// <returns>Пустая OperationResponse; наружу она не возвращается как успешный ответ.</returns>
    public static OperationResponse Empty(string operationId)
    {
        return new OperationResponse(operationId, Amount: "", Currency: "", Description: null, Status: "", ProviderPaymentId: null);
    }
}

/// <summary>
/// Одно событие истории операции, возвращаемое endpoint-ом /operations/{id}/events.
/// </summary>
/// <param name="EventId">Порядковый номер события внутри операции.</param>
/// <param name="Type">Тип события, обычно совпадает с целевым статусом.</param>
/// <param name="FromStatus">Предыдущий статус, если он был.</param>
/// <param name="ToStatus">Новый статус после события.</param>
/// <param name="Message">Человекочитаемое описание события.</param>
/// <param name="OccurredAt">UTC timestamp события.</param>
public sealed record OperationEventResponse(
    long EventId,
    string Type,
    string? FromStatus,
    string ToStatus,
    string Message,
    string OccurredAt);

/// <summary>
/// Ответ provider-simulator на успешный прием платежа.
/// </summary>
/// <param name="ProviderPaymentId">Идентификатор платежа на стороне провайдера.</param>
/// <param name="Status">Статус, который провайдер вернул на этапе приема запроса.</param>
public sealed record ProviderPaymentResponse(
    string ProviderPaymentId,
    string Status);
