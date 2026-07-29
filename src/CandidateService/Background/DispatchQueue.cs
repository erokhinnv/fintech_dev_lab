// File: Background/DispatchQueue.cs
// In-memory очередь operationId между submit endpoint и фоновым dispatcher-ом.

using System.Threading.Channels;

/// <summary>
/// Потокобезопасная очередь идентификаторов операций, ожидающих отправки провайдеру.
/// </summary>
public sealed class DispatchQueue
{
    private readonly Channel<string> _channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false
    });

    /// <summary>
    /// Добавляет operationId в очередь отправки.
    /// </summary>
    /// <param name="operationId">Идентификатор операции, которую нужно отправить провайдеру.</param>
    public void Enqueue(string operationId)
    {
        _channel.Writer.TryWrite(operationId);
    }

    /// <summary>
    /// Возвращает асинхронный поток operationId для единственного фонового читателя.
    /// </summary>
    /// <param name="cancellationToken">Токен остановки приложения.</param>
    /// <returns>Асинхронный поток идентификаторов операций.</returns>
    public IAsyncEnumerable<string> ReadAllAsync(CancellationToken cancellationToken)
    {
        return _channel.Reader.ReadAllAsync(cancellationToken);
    }
}
