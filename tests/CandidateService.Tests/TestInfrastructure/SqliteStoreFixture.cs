// Файл: TestInfrastructure/SqliteStoreFixture.cs
// Временное SQLite-хранилище для тестов, которые проверяют реальное поведение слоя хранения.

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

/// <summary>
/// Владеет уникальным SQLite-файлом для одного теста и инициализирует схему БД.
/// </summary>
public sealed class SqliteStoreFixture : IDisposable
{
    // Временная директория хранится отдельно, чтобы после теста удалить саму БД и WAL/SHM-файлы SQLite.
    private readonly string _directory;

    /// <summary>
    /// Создает тестовую обвязку вокруг уже инициализированного SqliteStore.
    /// </summary>
    /// <param name="directory">Временная директория, принадлежащая тестовой обвязке.</param>
    /// <param name="store">Инициализированное SQLite-хранилище.</param>
    private SqliteStoreFixture(string directory, string databasePath, SqliteStore store)
    {
        _directory = directory;
        DatabasePath = databasePath;
        Store = store;
    }

    /// <summary>
    /// Возвращает путь к SQLite-файлу, чтобы интеграционные тесты могли проверить внутренние поля, не опубликованные через API хранилища.
    /// </summary>
    public string DatabasePath { get; }

    /// <summary>
    /// Возвращает инициализированный экземпляр хранилища.
    /// </summary>
    public SqliteStore Store { get; }

    /// <summary>
    /// Создает тестовую обвязку с готовой SQLite-схемой.
    /// </summary>
    /// <returns>Готовая к использованию тестовая обвязка хранилища.</returns>
    public static async Task<SqliteStoreFixture> CreateAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "CandidateServiceTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        var databasePath = Path.Combine(directory, "candidate.db");

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SQLITE_PATH"] = databasePath
            })
            .Build();

        var store = new SqliteStore(configuration, NullLogger<SqliteStore>.Instance);
        await store.InitializeAsync(CancellationToken.None);

        return new SqliteStoreFixture(directory, databasePath, store);
    }

    /// <summary>
    /// Пытается удалить временную директорию БД после завершения теста.
    /// </summary>
    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
