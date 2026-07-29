// File: Persistence/SqliteStore.cs
// SQLite-хранилище операций, событий и callback-квитанций. Этот класс держит основные
// транзакционные гарантии: идемпотентность submit, устойчивость после рестарта и финализацию по receipt.

using System.Globalization;
using Microsoft.Data.Sqlite;

/// <summary>
/// Репозиторий/хранилище для платежных операций, их истории и квитанций провайдера.
/// </summary>
public sealed class SqliteStore
{
    private const string SqliteUtcNow = "strftime('%Y-%m-%dT%H:%M:%fZ', 'now')";
    private readonly string _connectionString;
    private readonly ILogger<SqliteStore> _logger;

    /// <summary>
    /// Создает SQLite-хранилище и подготавливает путь к файлу базы данных.
    /// </summary>
    /// <param name="configuration">Конфигурация приложения; читает SQLITE_PATH.</param>
    /// <param name="logger">Логгер для важных конфликтов и повторов.</param>
    public SqliteStore(IConfiguration configuration, ILogger<SqliteStore> logger)
    {
        _logger = logger;

        var databasePath = RequiredConfiguration.GetValue(configuration, "SQLITE_PATH");
        var directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true
        };

        _connectionString = builder.ToString();
    }

    /// <summary>
    /// Инициализирует SQLite PRAGMA-настройки и создает таблицы, если их еще нет.
    /// </summary>
    /// <param name="cancellationToken">Токен остановки приложения.</param>
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);

        await ExecuteNonQueryAsync(connection, null, "PRAGMA journal_mode=WAL;", cancellationToken);
        await ExecuteNonQueryAsync(connection, null, "PRAGMA synchronous=NORMAL;", cancellationToken);
        await ExecuteNonQueryAsync(connection, null, "PRAGMA foreign_keys=ON;", cancellationToken);
        await ExecuteNonQueryAsync(connection, null, "PRAGMA busy_timeout=5000;", cancellationToken);

        await ExecuteNonQueryAsync(connection, null, $"""
            CREATE TABLE IF NOT EXISTS operations (
                operation_id TEXT PRIMARY KEY,
                amount TEXT NOT NULL,
                currency TEXT NOT NULL,
                description TEXT NULL,
                status TEXT NOT NULL,
                provider_payment_id TEXT NULL,
                created_at TEXT NOT NULL DEFAULT ({SqliteUtcNow}),
                updated_at TEXT NOT NULL DEFAULT ({SqliteUtcNow})
            );
            """, cancellationToken);

        await ExecuteNonQueryAsync(connection, null, $"""
            CREATE TABLE IF NOT EXISTS operation_events (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                operation_id TEXT NOT NULL,
                event_id INTEGER NOT NULL,
                type TEXT NOT NULL,
                from_status TEXT NULL,
                to_status TEXT NOT NULL,
                message TEXT NOT NULL,
                occurred_at TEXT NOT NULL DEFAULT ({SqliteUtcNow}),
                FOREIGN KEY(operation_id) REFERENCES operations(operation_id) ON DELETE CASCADE,
                UNIQUE(operation_id, event_id)
            );
            """, cancellationToken);

        await ExecuteNonQueryAsync(connection, null, $"""
            CREATE TABLE IF NOT EXISTS receipts (
                operation_id TEXT NOT NULL,
                provider_payment_id TEXT NOT NULL,
                result TEXT NOT NULL,
                message TEXT NOT NULL,
                receipt_occurred_at TEXT NOT NULL,
                received_at TEXT NOT NULL DEFAULT ({SqliteUtcNow}),
                PRIMARY KEY(operation_id, provider_payment_id, result),
                FOREIGN KEY(operation_id) REFERENCES operations(operation_id) ON DELETE CASCADE
            );
            """, cancellationToken);

    }

    /// <summary>
    /// Создает новую операцию в статусе CREATED и пишет первое событие истории.
    /// </summary>
    /// <param name="request">Валидированный запрос создания операции.</param>
    /// <param name="cancellationToken">Токен отмены HTTP-запроса.</param>
    /// <returns>Created=true при новой записи; Created=false при конфликте operationId.</returns>
    public async Task<CreateOperationResult> CreateOperationAsync(
        CreateOperationRequest request,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        var operation = new OperationResponse(
            request.OperationId,
            request.Amount,
            "RUB",
            request.Description,
            OperationStatuses.Created,
            ProviderPaymentId: null);

        try
        {
            // operation_id является PRIMARY KEY, поэтому SQLite сам защищает нас от дублей.
            await ExecuteNonQueryAsync(connection, transaction, $"""
                INSERT INTO operations (
                    operation_id,
                    amount,
                    currency,
                    description,
                    status,
                    provider_payment_id
                )
                VALUES (
                    @operation_id,
                    @amount,
                    @currency,
                    @description,
                    @status,
                    NULL
                );
                """, cancellationToken, command =>
            {
                command.Parameters.AddWithValue("@operation_id", operation.OperationId);
                command.Parameters.AddWithValue("@amount", operation.Amount);
                command.Parameters.AddWithValue("@currency", operation.Currency);
                command.Parameters.AddWithValue("@description", (object?)operation.Description ?? DBNull.Value);
                command.Parameters.AddWithValue("@status", operation.Status);
            });

            await InsertEventAsync(
                connection,
                transaction,
                operation.OperationId,
                type: OperationStatuses.Created,
                fromStatus: null,
                toStatus: OperationStatuses.Created,
                message: "Operation created",
                cancellationToken);

            await transaction.CommitAsync(cancellationToken);
            return new CreateOperationResult(Created: true, operation);
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        {
            // Constraint violation означает повторный operationId. Не меняем существующую запись:
            // endpoint превратит такой результат в HTTP 409.
            _logger.LogInformation(exception, "Operation already exists: {OperationId}", request.OperationId);
            await transaction.RollbackAsync(cancellationToken);

            var existing = await GetOperationAsync(request.OperationId, cancellationToken);
            return new CreateOperationResult(Created: false, existing ?? operation);
        }
    }

    /// <summary>
    /// Идемпотентно переводит операцию CREATED -> PROCESSING и фиксирует событие submit.
    /// </summary>
    /// <param name="operationId">Идентификатор операции из URL.</param>
    /// <param name="cancellationToken">Токен отмены HTTP-запроса.</param>
    /// <returns>Accepted=true только для первого успешного submit.</returns>
    public async Task<SubmitOperationResult> SubmitOperationAsync(
        string operationId,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        // Условие status = CREATED делает submit идемпотентным и безопасным при конкурентных запросах:
        // только один запрос сможет изменить строку и получить rows == 1.
        var rows = await ExecuteNonQueryAsync(connection, transaction, $"""
            UPDATE operations
            SET status = @processing,
                updated_at = {SqliteUtcNow}
            WHERE operation_id = @operation_id
              AND status = @created;
            """, cancellationToken, command =>
        {
            command.Parameters.AddWithValue("@processing", OperationStatuses.Processing);
            command.Parameters.AddWithValue("@operation_id", operationId);
            command.Parameters.AddWithValue("@created", OperationStatuses.Created);
        });

        if (rows == 1)
        {
            // Событие пишется в той же транзакции, что и смена статуса, чтобы история не расходилась
            // с текущим состоянием операции.
            await InsertEventAsync(
                connection,
                transaction,
                operationId,
                type: OperationStatuses.Processing,
                fromStatus: OperationStatuses.Created,
                toStatus: OperationStatuses.Processing,
                message: "Submit intent persisted",
                cancellationToken);

            var operation = await GetOperationAsync(connection, transaction, operationId, cancellationToken)
                ?? throw new InvalidOperationException("Operation disappeared after submit update.");

            await transaction.CommitAsync(cancellationToken);
            return new SubmitOperationResult(Accepted: true, NotFound: false, operation);
        }

        // Если UPDATE ничего не поменял, операция либо отсутствует, либо уже была отправлена/завершена.
        // В обоих случаях возвращаем наружу текущее состояние вместо повторного перехода.
        var existing = await GetOperationAsync(connection, transaction, operationId, cancellationToken);
        if (existing is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new SubmitOperationResult(Accepted: false, NotFound: true, OperationResponse.Empty(operationId));
        }

        await transaction.CommitAsync(cancellationToken);
        return new SubmitOperationResult(Accepted: false, NotFound: false, existing);
    }

    /// <summary>
    /// Обрабатывает callback-квитанцию провайдера и финализирует операцию.
    /// </summary>
    /// <param name="request">Валидированная квитанция от provider-simulator.</param>
    /// <param name="cancellationToken">Токен отмены HTTP-запроса.</param>
    /// <returns>Результат обработки, который endpoint преобразует в HTTP статус.</returns>
    public async Task<ReceiptProcessingResult> ProcessReceiptAsync(
        ReceiptRequest request,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        // No-op UPDATE берет write lock на строку операции. Это упрощает конкурентную обработку
        // нескольких callback-ов для одной операции в SQLite.
        var lockedRows = await ExecuteNonQueryAsync(connection, transaction, """
            UPDATE operations
            SET updated_at = updated_at
            WHERE operation_id = @operation_id;
            """, cancellationToken, command => command.Parameters.AddWithValue("@operation_id", request.OperationId));

        if (lockedRows == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return ReceiptProcessingResult.NotFound;
        }

        var operation = await GetOperationAsync(connection, transaction, request.OperationId, cancellationToken);
        if (operation is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return ReceiptProcessingResult.NotFound;
        }

        if (operation.ProviderPaymentId is not null &&
            !string.Equals(operation.ProviderPaymentId, request.ProviderPaymentId, StringComparison.Ordinal))
        {
            // После связывания операции с providerPaymentId другая квитанция для этой операции
            // считается конфликтом, чтобы не смешать разные платежи.
            await transaction.RollbackAsync(cancellationToken);
            return ReceiptProcessingResult.ProviderPaymentConflict;
        }

        // Таблица receipts имеет PRIMARY KEY по operationId/providerPaymentId/result, поэтому повторная
        // доставка той же квитанции не создаст повторного перехода статуса.
        var receiptInserted = await InsertReceiptIfNewAsync(connection, transaction, request, cancellationToken);
        if (!receiptInserted)
        {
            await transaction.CommitAsync(cancellationToken);
            return ReceiptProcessingResult.Accepted;
        }

        await ExecuteNonQueryAsync(connection, transaction, $"""
            UPDATE operations
            SET provider_payment_id = COALESCE(provider_payment_id, @provider_payment_id),
                updated_at = {SqliteUtcNow}
            WHERE operation_id = @operation_id;
            """, cancellationToken, command =>
        {
            command.Parameters.AddWithValue("@provider_payment_id", request.ProviderPaymentId);
            command.Parameters.AddWithValue("@operation_id", request.OperationId);
        });

        if (operation.Status is OperationStatuses.Completed or OperationStatuses.Rejected)
        {
            // Финальный статус не переигрывается. Поздний противоположный receipt фиксируем в истории,
            // но текущий статус операции оставляем прежним.
            if (!string.Equals(operation.Status, request.Result, StringComparison.Ordinal))
            {
                await InsertEventAsync(
                    connection,
                    transaction,
                    operation.OperationId,
                    type: "RECEIPT_IGNORED",
                    fromStatus: operation.Status,
                    toStatus: operation.Status,
                    message: $"Ignored receipt result {request.Result}: {request.Message}",
                    cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return ReceiptProcessingResult.Accepted;
        }

        await ExecuteNonQueryAsync(connection, transaction, $"""
            UPDATE operations
            SET status = @result,
                provider_payment_id = @provider_payment_id,
                updated_at = {SqliteUtcNow}
            WHERE operation_id = @operation_id;
            """, cancellationToken, command =>
        {
            command.Parameters.AddWithValue("@result", request.Result);
            command.Parameters.AddWithValue("@provider_payment_id", request.ProviderPaymentId);
            command.Parameters.AddWithValue("@operation_id", request.OperationId);
        });

        await InsertEventAsync(
            connection,
            transaction,
            operation.OperationId,
            type: request.Result,
            fromStatus: operation.Status,
            toStatus: request.Result,
            message: request.Message,
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return ReceiptProcessingResult.Accepted;
    }

    /// <summary>
    /// Сохраняет providerPaymentId после ответа 202 Accepted от провайдера.
    /// </summary>
    /// <param name="operationId">Локальный operationId, отправленный провайдеру.</param>
    /// <param name="providerPaymentId">Идентификатор платежа, возвращенный провайдером.</param>
    /// <param name="cancellationToken">Токен отмены фоновой операции.</param>
    public async Task SaveProviderAcceptedAsync(
        string operationId,
        string providerPaymentId,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();

        // COALESCE не перезаписывает уже сохраненный providerPaymentId, а WHERE защищает от
        // связывания одной операции с двумя разными платежами провайдера.
        var rows = await ExecuteNonQueryAsync(connection, transaction, $"""
            UPDATE operations
            SET provider_payment_id = COALESCE(provider_payment_id, @provider_payment_id),
                updated_at = {SqliteUtcNow}
            WHERE operation_id = @operation_id
              AND (provider_payment_id IS NULL OR provider_payment_id = @provider_payment_id);
            """, cancellationToken, command =>
        {
            command.Parameters.AddWithValue("@provider_payment_id", providerPaymentId);
            command.Parameters.AddWithValue("@operation_id", operationId);
        });

        if (rows == 0)
        {
            _logger.LogWarning(
                "Provider accepted payment {ProviderPaymentId}, but operation {OperationId} is linked to another payment",
                providerPaymentId,
                operationId);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Возвращает текущее состояние операции по operationId.
    /// </summary>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="cancellationToken">Токен отмены запроса к БД.</param>
    /// <returns>Операция или null, если operationId неизвестен.</returns>
    public async Task<OperationResponse?> GetOperationAsync(string operationId, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        return await GetOperationAsync(connection, transaction: null, operationId, cancellationToken);
    }

    /// <summary>
    /// Проверяет наличие операции без чтения всех полей.
    /// </summary>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="cancellationToken">Токен отмены запроса к БД.</param>
    /// <returns>true, если операция есть в таблице operations.</returns>
    public async Task<bool> OperationExistsAsync(string operationId, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var value = await ExecuteScalarAsync<long>(connection, null, """
            SELECT COUNT(*)
            FROM operations
            WHERE operation_id = @operation_id;
            """, cancellationToken, command => command.Parameters.AddWithValue("@operation_id", operationId));

        return value > 0;
    }

    /// <summary>
    /// Возвращает историю событий операции в порядке их возникновения.
    /// </summary>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="cancellationToken">Токен отмены запроса к БД.</param>
    /// <returns>Список событий с eventId, статусами и сообщениями.</returns>
    public async Task<IReadOnlyList<OperationEventResponse>> GetOperationEventsAsync(
        string operationId,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT event_id,
                   type,
                   from_status,
                   to_status,
                   message,
                   occurred_at
            FROM operation_events
            WHERE operation_id = @operation_id
            ORDER BY event_id ASC;
            """;
        command.Parameters.AddWithValue("@operation_id", operationId);

        var events = new List<OperationEventResponse>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            events.Add(new OperationEventResponse(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5)));
        }

        return events;
    }

    /// <summary>
    /// Находит операции, которые были переведены в PROCESSING и должны быть отправлены или переотправлены.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены фонового scan-а.</param>
    /// <returns>Список operationId, отсортированный по времени обновления.</returns>
    public async Task<IReadOnlyList<string>> ListProcessingOperationIdsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT operation_id
            FROM operations
            WHERE status = @processing
            ORDER BY updated_at ASC;
            """;
        command.Parameters.AddWithValue("@processing", OperationStatuses.Processing);

        var operationIds = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            operationIds.Add(reader.GetString(0));
        }

        return operationIds;
    }

    /// <summary>
    /// Создает новый объект SqliteConnection с общей connection string.
    /// </summary>
    /// <returns>Неоткрытое SQLite-соединение.</returns>
    private SqliteConnection CreateConnection()
    {
        var connection = new SqliteConnection(_connectionString)
        {
            DefaultTimeout = 30
        };

        return connection;
    }

    /// <summary>
    /// Открывает SQLite-соединение и включает настройки, важные для каждого connection.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены открытия соединения.</param>
    /// <returns>Открытое SQLite-соединение.</returns>
    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await ExecuteNonQueryAsync(connection, null, "PRAGMA foreign_keys=ON;", cancellationToken);
        await ExecuteNonQueryAsync(connection, null, "PRAGMA busy_timeout=5000;", cancellationToken);
        return connection;
    }

    /// <summary>
    /// Читает операцию внутри существующего соединения и, при необходимости, транзакции.
    /// </summary>
    /// <param name="connection">Открытое SQLite-соединение.</param>
    /// <param name="transaction">Текущая транзакция или null для обычного чтения.</param>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <returns>Операция или null, если запись отсутствует.</returns>
    private static async Task<OperationResponse?> GetOperationAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string operationId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT operation_id,
                   amount,
                   currency,
                   description,
                   status,
                   provider_payment_id
            FROM operations
            WHERE operation_id = @operation_id;
            """;
        command.Parameters.AddWithValue("@operation_id", operationId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new OperationResponse(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5));
    }

    /// <summary>
    /// Добавляет событие истории операции с очередным eventId внутри той же транзакции.
    /// </summary>
    /// <param name="connection">Открытое SQLite-соединение.</param>
    /// <param name="transaction">Транзакция, в рамках которой меняется операция.</param>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="type">Тип события.</param>
    /// <param name="fromStatus">Предыдущий статус операции.</param>
    /// <param name="toStatus">Новый статус операции.</param>
    /// <param name="message">Описание причины события.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    private static async Task InsertEventAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string operationId,
        string type,
        string? fromStatus,
        string toStatus,
        string message,
        CancellationToken cancellationToken)
    {
        var nextEventId = await ExecuteScalarAsync<long>(connection, transaction, """
            SELECT COALESCE(MAX(event_id), 0) + 1
            FROM operation_events
            WHERE operation_id = @operation_id;
            """, cancellationToken, command => command.Parameters.AddWithValue("@operation_id", operationId));

        await ExecuteNonQueryAsync(connection, transaction, $"""
            INSERT INTO operation_events (
                operation_id,
                event_id,
                type,
                from_status,
                to_status,
                message
            )
            VALUES (
                @operation_id,
                @event_id,
                @type,
                @from_status,
                @to_status,
                @message
            );
            """, cancellationToken, command =>
        {
            command.Parameters.AddWithValue("@operation_id", operationId);
            command.Parameters.AddWithValue("@event_id", nextEventId);
            command.Parameters.AddWithValue("@type", type);
            command.Parameters.AddWithValue("@from_status", (object?)fromStatus ?? DBNull.Value);
            command.Parameters.AddWithValue("@to_status", toStatus);
            command.Parameters.AddWithValue("@message", message);
        });
    }

    /// <summary>
    /// Сохраняет callback-квитанцию, если такая комбинация operation/provider/result еще не приходила.
    /// </summary>
    /// <param name="connection">Открытое SQLite-соединение.</param>
    /// <param name="transaction">Транзакция обработки квитанции.</param>
    /// <param name="request">Квитанция провайдера.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <returns>true, если квитанция вставлена впервые; false при повторной доставке.</returns>
    private static async Task<bool> InsertReceiptIfNewAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ReceiptRequest request,
        CancellationToken cancellationToken)
    {
        var rows = await ExecuteNonQueryAsync(connection, transaction, $"""
            INSERT INTO receipts (
                operation_id,
                provider_payment_id,
                result,
                message,
                receipt_occurred_at
            )
            VALUES (
                @operation_id,
                @provider_payment_id,
                @result,
                @message,
                @receipt_occurred_at
            )
            ON CONFLICT(operation_id, provider_payment_id, result) DO NOTHING;
            """, cancellationToken, command =>
        {
            command.Parameters.AddWithValue("@operation_id", request.OperationId);
            command.Parameters.AddWithValue("@provider_payment_id", request.ProviderPaymentId);
            command.Parameters.AddWithValue("@result", request.Result);
            command.Parameters.AddWithValue("@message", request.Message);
            command.Parameters.AddWithValue("@receipt_occurred_at", request.OccurredAt.ToString("O", CultureInfo.InvariantCulture));
        });

        return rows == 1;
    }

    /// <summary>
    /// Выполняет SQL-команду, которая не возвращает набор строк.
    /// </summary>
    /// <param name="connection">Открытое SQLite-соединение.</param>
    /// <param name="transaction">Текущая транзакция или null.</param>
    /// <param name="commandText">SQL-текст команды.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <param name="configure">Callback для добавления параметров команды.</param>
    /// <returns>Количество измененных строк.</returns>
    private static async Task<int> ExecuteNonQueryAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string commandText,
        CancellationToken cancellationToken,
        Action<SqliteCommand>? configure = null)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = commandText;
        configure?.Invoke(command);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Выполняет SQL-запрос, возвращающий единственное скалярное значение.
    /// </summary>
    /// <typeparam name="T">Ожидаемый тип значения.</typeparam>
    /// <param name="connection">Открытое SQLite-соединение.</param>
    /// <param name="transaction">Текущая транзакция или null.</param>
    /// <param name="commandText">SQL-текст запроса.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <param name="configure">Callback для добавления параметров команды.</param>
    /// <returns>Скалярное значение, приведенное к типу T.</returns>
    private static async Task<T> ExecuteScalarAsync<T>(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string commandText,
        CancellationToken cancellationToken,
        Action<SqliteCommand>? configure = null)
        where T : notnull
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = commandText;
        configure?.Invoke(command);

        var value = await command.ExecuteScalarAsync(cancellationToken);
        if (value is null or DBNull)
        {
            throw new InvalidOperationException("Expected scalar query to return a value.");
        }

        return (T)Convert.ChangeType(value, typeof(T), CultureInfo.InvariantCulture);
    }
}
