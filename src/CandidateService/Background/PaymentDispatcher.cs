// File: Background/PaymentDispatcher.cs
// Фоновый worker, который отправляет PROCESSING операции в provider-simulator.

/// <summary>
/// Hosted service, который читает очередь отправки и повторно подбирает PROCESSING операции после рестарта.
/// </summary>
public sealed class PaymentDispatcher : BackgroundService
{
    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(5);
    private readonly DispatchQueue _queue;
    private readonly ProviderClient _providerClient;
    private readonly SqliteStore _store;
    private readonly ILogger<PaymentDispatcher> _logger;

    /// <summary>
    /// Создает dispatcher с очередью, клиентом провайдера, хранилищем и логгером.
    /// </summary>
    /// <param name="queue">Очередь operationId, созданных submit endpoint-ом.</param>
    /// <param name="providerClient">HTTP-клиент provider-simulator.</param>
    /// <param name="store">Хранилище операций и событий.</param>
    /// <param name="logger">Логгер фонового worker-а.</param>
    public PaymentDispatcher(
        DispatchQueue queue,
        ProviderClient providerClient,
        SqliteStore store,
        ILogger<PaymentDispatcher> logger)
    {
        _queue = queue;
        _providerClient = providerClient;
        _store = store;
        _logger = logger;
    }

    /// <summary>
    /// Запускает два цикла: периодический scan БД и последовательное чтение очереди.
    /// </summary>
    /// <param name="stoppingToken">Токен остановки приложения.</param>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await EnqueueProcessingOperationsAsync(stoppingToken);

        var scanner = ScanLoopAsync(stoppingToken);
        var consumer = ConsumeQueueAsync(stoppingToken);

        await Task.WhenAll(scanner, consumer);
    }

    /// <summary>
    /// Периодически перечитывает БД и возвращает в очередь операции, которые остались в PROCESSING.
    /// </summary>
    /// <param name="stoppingToken">Токен остановки приложения.</param>
    private async Task ScanLoopAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(ScanInterval);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await EnqueueProcessingOperationsAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// Находит все PROCESSING операции и добавляет их в очередь отправки.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены запроса к хранилищу.</param>
    private async Task EnqueueProcessingOperationsAsync(CancellationToken cancellationToken)
    {
        var operationIds = await _store.ListProcessingOperationIdsAsync(cancellationToken);
        foreach (var operationId in operationIds)
        {
            _queue.Enqueue(operationId);
        }
    }

    /// <summary>
    /// Последовательно читает operationId из очереди и отправляет каждую операцию.
    /// </summary>
    /// <param name="stoppingToken">Токен остановки приложения.</param>
    private async Task ConsumeQueueAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var operationId in _queue.ReadAllAsync(stoppingToken))
            {
                await DispatchOperationAsync(operationId, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// Проверяет актуальный статус операции и отправляет ее провайдеру, если она все еще PROCESSING.
    /// </summary>
    /// <param name="operationId">Идентификатор операции для отправки.</param>
    /// <param name="cancellationToken">Токен отмены текущей попытки.</param>
    private async Task DispatchOperationAsync(string operationId, CancellationToken cancellationToken)
    {
        var operation = await _store.GetOperationAsync(operationId, cancellationToken);
        if (operation is null || operation.Status != OperationStatuses.Processing)
        {
            return;
        }

        using var scope = _logger.BeginScope(new Dictionary<string, object?>
        {
            ["operationId"] = operation.OperationId,
            ["providerPaymentId"] = operation.ProviderPaymentId
        });

        var response = await _providerClient.SendPaymentAsync(operation, cancellationToken);
        if (response is null)
        {
            return;
        }

        await _store.SaveProviderAcceptedAsync(
            operation.OperationId,
            response.ProviderPaymentId,
            cancellationToken);
    }
}
