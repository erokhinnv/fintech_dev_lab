// File: Models/ProviderPaymentRequest.cs
// DTO запроса, который candidate-service отправляет в provider-simulator.

/// <summary>
/// Тело POST /payments для provider-simulator.
/// </summary>
/// <param name="OperationId">Локальный идентификатор операции; также используется как idempotency key.</param>
/// <param name="Amount">Сумма платежа в строковом decimal-формате.</param>
/// <param name="Currency">Валюта платежа; в задании поддерживается RUB.</param>
public sealed record ProviderPaymentRequest(
    string OperationId,
    string Amount,
    string Currency);
