// File: Provider/ProviderClient.cs
// HTTP-клиент provider-simulator: отправляет платеж и обрабатывает временные ошибки.

using System.Net;
using System.Net.Http.Json;

/// <summary>
/// Инкапсулирует HTTP-протокол отправки платежа внешнему провайдеру.
/// </summary>
public sealed class ProviderClient
{
    private const int MaxAttempts = 5;
    private readonly HttpClient _httpClient;
    private readonly ILogger<ProviderClient> _logger;

    /// <summary>
    /// Создает клиент провайдера поверх HttpClient, настроенного через HttpClientFactory.
    /// </summary>
    /// <param name="httpClient">HTTP-клиент с BaseAddress из PROVIDER_URL.</param>
    /// <param name="logger">Логгер запросов к провайдеру.</param>
    public ProviderClient(HttpClient httpClient, ILogger<ProviderClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <summary>
    /// Отправляет операцию в provider-simulator с идемпотентным ключом и retry на временных ошибках.
    /// </summary>
    /// <param name="operation">Текущее состояние операции, которую нужно отправить.</param>
    /// <param name="cancellationToken">Токен отмены HTTP-запросов.</param>
    /// <returns>Ответ провайдера с providerPaymentId или null, если отправку нужно повторить позднее.</returns>
    public async Task<ProviderPaymentResponse?> SendPaymentAsync(
        OperationResponse operation,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            using var scope = _logger.BeginScope(new Dictionary<string, object?>
            {
                ["operationId"] = operation.OperationId,
                ["providerPaymentId"] = operation.ProviderPaymentId,
                ["attempt"] = attempt
            });

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "payments")
                {
                    Content = JsonContent.Create(new ProviderPaymentRequest(
                        operation.OperationId,
                        operation.Amount,
                        operation.Currency))
                };

                request.Headers.TryAddWithoutValidation("Idempotency-Key", operation.OperationId);
                request.Headers.TryAddWithoutValidation("X-Correlation-ID", operation.OperationId);

                using var response = await _httpClient.SendAsync(request, cancellationToken);
                if (response.StatusCode == HttpStatusCode.Accepted)
                {
                    var providerResponse = await response.Content.ReadFromJsonAsync<ProviderPaymentResponse>(
                        cancellationToken: cancellationToken);

                    if (providerResponse?.ProviderPaymentId is { Length: > 0 })
                    {
                        _logger.LogInformation("Provider accepted payment");
                        return providerResponse;
                    }

                    _logger.LogWarning("Provider returned 202 without providerPaymentId");
                    return null;
                }

                if (response.StatusCode == HttpStatusCode.ServiceUnavailable ||
                    (int)response.StatusCode >= 500)
                {
                    _logger.LogWarning("Provider returned transient status {StatusCode}", (int)response.StatusCode);
                    await DelayBeforeRetryAsync(attempt, cancellationToken);
                    continue;
                }

                _logger.LogWarning("Provider returned non-retriable status {StatusCode}", (int)response.StatusCode);
                return null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
            {
                _logger.LogWarning(exception, "Provider request failed");
                await DelayBeforeRetryAsync(attempt, cancellationToken);
            }
        }

        _logger.LogWarning("Provider attempts exhausted; operation remains PROCESSING");
        return null;
    }

    /// <summary>
    /// Вычисляет задержку перед следующей попыткой: exponential backoff с небольшим jitter.
    /// </summary>
    /// <param name="attempt">Номер уже выполненной попытки.</param>
    /// <param name="cancellationToken">Токен отмены ожидания.</param>
    /// <returns>Task, завершающийся после задержки или сразу на последней попытке.</returns>
    private static Task DelayBeforeRetryAsync(int attempt, CancellationToken cancellationToken)
    {
        if (attempt >= MaxAttempts)
        {
            return Task.CompletedTask;
        }

        var exponentialMs = Math.Min(5_000, 200 * Math.Pow(2, attempt - 1));
        var jitterMs = Random.Shared.Next(0, 250);
        return Task.Delay(TimeSpan.FromMilliseconds(exponentialMs + jitterMs), cancellationToken);
    }
}
