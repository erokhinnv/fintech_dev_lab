// File: Models/OperationStatuses.cs
// Строковые статусы операции, которые сохраняются в SQLite и возвращаются через API.

/// <summary>
/// Допустимые статусы жизненного цикла платежной операции.
/// </summary>
public static class OperationStatuses
{
    /// <summary>Операция создана локально, но еще не отправлена провайдеру.</summary>
    public const string Created = "CREATED";

    /// <summary>Submit зафиксирован, операция ожидает или проходит отправку провайдеру.</summary>
    public const string Processing = "PROCESSING";

    /// <summary>Провайдер прислал успешную финальную квитанцию.</summary>
    public const string Completed = "COMPLETED";

    /// <summary>Провайдер прислал финальную квитанцию об отказе.</summary>
    public const string Rejected = "REJECTED";
}
