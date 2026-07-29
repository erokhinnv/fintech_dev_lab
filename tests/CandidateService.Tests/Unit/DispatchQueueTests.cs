// Файл: Unit/DispatchQueueTests.cs
// Модульные тесты очереди в памяти для фонового диспетчера.

/// <summary>
/// Проверяет FIFO-поведение DispatchQueue.
/// </summary>
public sealed class DispatchQueueTests
{
    /// <summary>
    /// Читает идентификаторы операций в том же порядке, в котором они были добавлены в очередь.
    /// </summary>
    [Fact]
    public async Task ReadAllAsync_ReturnsEnqueuedOperationsInOrder()
    {
        var queue = new DispatchQueue();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(1));

        queue.Enqueue("op-1");
        queue.Enqueue("op-2");

        await using var enumerator = queue.ReadAllAsync(cancellation.Token).GetAsyncEnumerator(cancellation.Token);

        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal("op-1", enumerator.Current);

        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal("op-2", enumerator.Current);
    }
}
