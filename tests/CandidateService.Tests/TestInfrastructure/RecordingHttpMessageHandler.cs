// Файл: TestInfrastructure/RecordingHttpMessageHandler.cs
// Общий заглушечный HTTP-обработчик для модульных и интеграционных тестов вокруг ProviderClient.

using System.Net;
using System.Net.Http.Json;

/// <summary>
/// Перехватывает исходящие HTTP-запросы и возвращает заранее подготовленные ответы без реальных сетевых вызовов.
/// </summary>
public sealed class RecordingHttpMessageHandler : HttpMessageHandler
{
    // Синхронизирует доступ к спискам запросов и ответов: заглушечный обработчик может вызываться из фонового диспетчера.
    private readonly object _gate = new();

    // Очередь ответов позволяет каждому тесту точно задать сценарий провайдера: успех, 503, 400 или исключение.
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses = new();

    // Список снимков запросов нужен для проверок заголовков, URL и JSON-тела после вызова ProviderClient.
    private readonly List<RecordedHttpRequest> _requests = [];

    /// <summary>
    /// Возвращает снимок запросов, которые дошли до заглушечного обработчика.
    /// </summary>
    public IReadOnlyList<RecordedHttpRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return _requests.ToArray();
            }
        }
    }

    /// <summary>
    /// Возвращает количество перехваченных запросов.
    /// </summary>
    public int RequestCount
    {
        get
        {
            lock (_gate)
            {
                return _requests.Count;
            }
        }
    }

    /// <summary>
    /// Добавляет JSON-ответ, который будет возвращен на следующий HTTP-запрос.
    /// </summary>
    /// <param name="statusCode">HTTP-статус ответа.</param>
    /// <param name="body">Необязательное JSON-тело ответа.</param>
    public void EnqueueJsonResponse(HttpStatusCode statusCode, object? body = null)
    {
        EnqueueResponse(_ => new HttpResponseMessage(statusCode)
        {
            Content = body is null ? null : JsonContent.Create(body)
        });
    }

    /// <summary>
    /// Добавляет фабрику ответа, которая будет использована для следующего HTTP-запроса.
    /// </summary>
    /// <param name="responseFactory">Фабрика, вызываемая при получении запроса.</param>
    public void EnqueueResponse(Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
    {
        lock (_gate)
        {
            _responses.Enqueue(responseFactory);
        }
    }

    /// <summary>
    /// Ждет, пока обработчик перехватит как минимум ожидаемое количество запросов.
    /// </summary>
    /// <param name="expectedCount">Минимальное количество запросов, которого нужно дождаться.</param>
    /// <param name="timeout">Максимальное время ожидания.</param>
    /// <returns>true, если нужное количество запросов появилось до таймаута; иначе false.</returns>
    public async Task<bool> WaitForRequestCountAsync(int expectedCount, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (RequestCount >= expectedCount)
            {
                return true;
            }

            await Task.Delay(25);
        }

        return RequestCount >= expectedCount;
    }

    /// <summary>
    /// Сохраняет запрос и возвращает следующий ответ из очереди.
    /// </summary>
    /// <param name="request">Исходящий запрос из тестируемого кода.</param>
    /// <param name="cancellationToken">Токен отмены для чтения тела запроса.</param>
    /// <returns>Заглушечный HTTP-ответ.</returns>
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var body = request.Content is null
            ? null
            : await request.Content.ReadAsStringAsync(cancellationToken);

        Func<HttpRequestMessage, HttpResponseMessage>? responseFactory;
        lock (_gate)
        {
            _requests.Add(new RecordedHttpRequest(
                request.Method,
                request.RequestUri,
                body,
                request.Headers.ToDictionary(header => header.Key, header => header.Value.ToArray())));

            responseFactory = _responses.Count == 0 ? null : _responses.Dequeue();
        }

        return responseFactory?.Invoke(request) ?? new HttpResponseMessage(HttpStatusCode.Accepted)
        {
            Content = JsonContent.Create(new ProviderPaymentResponse($"provider-{RequestCount}", "ACCEPTED"))
        };
    }
}

/// <summary>
/// Неизменяемый снимок HTTP-запроса, перехваченного RecordingHttpMessageHandler.
/// </summary>
/// <param name="Method">HTTP-метод.</param>
/// <param name="RequestUri">Абсолютный или относительный URI запроса.</param>
/// <param name="Body">Сериализованное тело запроса.</param>
/// <param name="Headers">Заголовки запроса по имени.</param>
public sealed record RecordedHttpRequest(
    HttpMethod Method,
    Uri? RequestUri,
    string? Body,
    IReadOnlyDictionary<string, string[]> Headers);
