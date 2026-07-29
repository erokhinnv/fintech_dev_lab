// File: Models/StoreResults.cs
// Результаты команд хранилища, позволяющие endpoints выбрать правильный HTTP статус.

/// <summary>
/// Результат попытки создать операцию.
/// </summary>
/// <param name="Created">true, если запись была создана; false, если operationId уже существовал.</param>
/// <param name="Operation">Созданная или уже существующая операция.</param>
public sealed record CreateOperationResult(
    bool Created,
    OperationResponse Operation);

/// <summary>
/// Результат попытки отправить операцию в обработку.
/// </summary>
/// <param name="Accepted">true, если submit впервые перевел операцию CREATED -> PROCESSING.</param>
/// <param name="NotFound">true, если операция с таким operationId отсутствует.</param>
/// <param name="Operation">Актуальное состояние операции, если она существует.</param>
public sealed record SubmitOperationResult(
    bool Accepted,
    bool NotFound,
    OperationResponse Operation);

/// <summary>
/// Итог транзакционной обработки callback-квитанции.
/// </summary>
public enum ReceiptProcessingResult
{
    /// <summary>Квитанция принята или уже была обработана ранее.</summary>
    Accepted,

    /// <summary>Квитанция пришла для неизвестной операции.</summary>
    NotFound,

    /// <summary>Квитанция ссылается на другой providerPaymentId, чем уже связан с операцией.</summary>
    ProviderPaymentConflict
}
