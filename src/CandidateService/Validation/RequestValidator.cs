// File: Validation/RequestValidator.cs
// Валидация входных DTO до записи в БД или обработки callback-а.

using System.Globalization;
using System.Text.RegularExpressions;

/// <summary>
/// Содержит синхронные проверки входных запросов API.
/// </summary>
public static partial class RequestValidator
{
    /// <summary>
    /// Проверяет запрос создания операции: обязательный operationId, положительную сумму и валюту RUB.
    /// </summary>
    /// <param name="request">DTO из тела POST /operations.</param>
    /// <returns>Текст ошибки для ответа 400 или null, если запрос валиден.</returns>
    public static string? ValidateCreateOperation(CreateOperationRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.OperationId))
        {
            return "operationId is required";
        }

        if (!IsValidAmount(request.Amount))
        {
            return "amount must be a positive decimal string with no more than two fractional digits";
        }

        if (!string.Equals(request.Currency, "RUB", StringComparison.Ordinal))
        {
            return "currency must be RUB";
        }

        return null;
    }

    /// <summary>
    /// Проверяет callback-квитанцию от провайдера перед транзакционной обработкой.
    /// </summary>
    /// <param name="request">DTO из тела POST /receipts.</param>
    /// <returns>Текст ошибки для ответа 400 или null, если квитанция валидна.</returns>
    public static string? ValidateReceipt(ReceiptRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.OperationId))
        {
            return "operationId is required";
        }

        if (string.IsNullOrWhiteSpace(request.ProviderPaymentId))
        {
            return "providerPaymentId is required";
        }

        if (!string.Equals(request.Result, OperationStatuses.Completed, StringComparison.Ordinal) &&
            !string.Equals(request.Result, OperationStatuses.Rejected, StringComparison.Ordinal))
        {
            return "result must be COMPLETED or REJECTED";
        }

        if (string.IsNullOrWhiteSpace(request.Message))
        {
            return "message is required";
        }

        if (request.OccurredAt == default)
        {
            return "occurredAt is required";
        }

        return null;
    }

    /// <summary>
    /// Проверяет, что сумма записана как положительное десятичное число с максимум двумя знаками после точки.
    /// </summary>
    /// <param name="value">Строковое представление суммы из API.</param>
    /// <returns>true, если сумма подходит для платежной операции.</returns>
    private static bool IsValidAmount(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !AmountRegex().IsMatch(value))
        {
            return false;
        }

        return decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
            && amount > 0m;
    }

    /// <summary>
    /// Компилируемый source-generated regex для быстрой проверки формата суммы.
    /// </summary>
    [GeneratedRegex(@"^\d+(\.\d{1,2})?$", RegexOptions.CultureInvariant)]
    private static partial Regex AmountRegex();
}
