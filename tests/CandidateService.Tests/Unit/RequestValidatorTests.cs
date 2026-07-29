// Файл: Unit/RequestValidatorTests.cs
// Модульные тесты синхронных правил валидации входных API-запросов.

/// <summary>
/// Проверяет правила валидации для создания операций и квитанций обратного вызова от провайдера.
/// </summary>
public sealed class RequestValidatorTests
{
    /// <summary>
    /// Проверяет строки суммы, которые должны приниматься маршрутом POST /operations.
    /// </summary>
    /// <param name="amount">Строка суммы для проверки.</param>
    [Theory]
    [InlineData("0.01")]
    [InlineData("1")]
    [InlineData("1.2")]
    [InlineData("1.23")]
    [InlineData("001.20")]
    public void ValidateCreateOperation_AcceptsValidAmounts(string amount)
    {
        var error = RequestValidator.ValidateCreateOperation(new CreateOperationRequest(
            "op-1",
            amount,
            "RUB",
            "Valid payment"));

        Assert.Null(error);
    }

    /// <summary>
    /// Проверяет строки суммы, которые должны отклоняться до записи в хранилище.
    /// </summary>
    /// <param name="amount">Строка суммы для проверки.</param>
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("0.00")]
    [InlineData("-1")]
    [InlineData("1.234")]
    [InlineData("1.")]
    [InlineData("1,23")]
    [InlineData("abc")]
    public void ValidateCreateOperation_RejectsInvalidAmounts(string? amount)
    {
        var error = RequestValidator.ValidateCreateOperation(new CreateOperationRequest(
            "op-1",
            amount!,
            "RUB",
            null));

        Assert.Equal("amount must be a positive decimal string with no more than two fractional digits", error);
    }

    /// <summary>
    /// Проверяет, что пустые идентификаторы операции отклоняются.
    /// </summary>
    /// <param name="operationId">Кандидат в идентификатор операции.</param>
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(null)]
    public void ValidateCreateOperation_RejectsMissingOperationId(string? operationId)
    {
        var error = RequestValidator.ValidateCreateOperation(new CreateOperationRequest(
            operationId!,
            "10.00",
            "RUB",
            null));

        Assert.Equal("operationId is required", error);
    }

    /// <summary>
    /// Проверяет ограничение на единственную поддержанную валюту.
    /// </summary>
    /// <param name="currency">Кандидат в код валюты.</param>
    [Theory]
    [InlineData("USD")]
    [InlineData("rub")]
    [InlineData("")]
    [InlineData(null)]
    public void ValidateCreateOperation_RejectsUnsupportedCurrency(string? currency)
    {
        var error = RequestValidator.ValidateCreateOperation(new CreateOperationRequest(
            "op-1",
            "10.00",
            currency!,
            null));

        Assert.Equal("currency must be RUB", error);
    }

    /// <summary>
    /// Проверяет, что оба финальных результата receipt принимаются валидатором.
    /// </summary>
    /// <param name="result">Результат receipt для проверки.</param>
    [Theory]
    [InlineData(OperationStatuses.Completed)]
    [InlineData(OperationStatuses.Rejected)]
    public void ValidateReceipt_AcceptsFinalResults(string result)
    {
        var error = RequestValidator.ValidateReceipt(new ReceiptRequest(
            "provider-1",
            "op-1",
            result,
            "done",
            DateTimeOffset.UtcNow));

        Assert.Null(error);
    }

    /// <summary>
    /// Проверяет, что квитанция без связи с операцией или платежом провайдера отклоняется.
    /// </summary>
    /// <param name="providerPaymentId">Кандидат в идентификатор платежа у провайдера.</param>
    /// <param name="operationId">Кандидат в идентификатор операции.</param>
    /// <param name="expectedError">Ожидаемый текст ошибки валидации.</param>
    [Theory]
    [InlineData("", "op-1", "providerPaymentId is required")]
    [InlineData(null, "op-1", "providerPaymentId is required")]
    [InlineData("provider-1", "", "operationId is required")]
    [InlineData("provider-1", null, "operationId is required")]
    [InlineData("provider-1", "op-1", "result must be COMPLETED or REJECTED")]
    public void ValidateReceipt_RejectsInvalidReceipts(
        string? providerPaymentId,
        string? operationId,
        string expectedError)
    {
        var result = expectedError == "result must be COMPLETED or REJECTED"
            ? "PROCESSING"
            : OperationStatuses.Completed;

        var error = RequestValidator.ValidateReceipt(new ReceiptRequest(
            providerPaymentId!,
            operationId!,
            result,
            "message",
            DateTimeOffset.UtcNow));

        Assert.Equal(expectedError, error);
    }

    /// <summary>
    /// Проверяет, что квитанция без сообщения провайдера отклоняется как неполная.
    /// </summary>
    /// <param name="message">Кандидат в сообщение провайдера.</param>
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(null)]
    public void ValidateReceipt_RejectsMissingMessage(string? message)
    {
        var error = RequestValidator.ValidateReceipt(new ReceiptRequest(
            "provider-1",
            "op-1",
            OperationStatuses.Completed,
            message!,
            DateTimeOffset.UtcNow));

        Assert.Equal("message is required", error);
    }

    /// <summary>
    /// Проверяет, что квитанция без времени события провайдера отклоняется как неполная.
    /// </summary>
    [Fact]
    public void ValidateReceipt_RejectsMissingOccurredAt()
    {
        var error = RequestValidator.ValidateReceipt(new ReceiptRequest(
            "provider-1",
            "op-1",
            OperationStatuses.Completed,
            "message",
            default));

        Assert.Equal("occurredAt is required", error);
    }
}
