// File: Program.cs
// Entry point сервиса кандидата: собирает ASP.NET Core приложение, регистрирует зависимости
// и подключает HTTP endpoints. Вся предметная логика вынесена в отдельные классы.

var builder = WebApplication.CreateBuilder(args);

// Логи выводятся в компактном однострочном формате, чтобы в docker compose logs было проще
// сопоставлять запросы, operationId и сообщения фонового обработчика.
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(options =>
{
    options.IncludeScopes = true;
    options.SingleLine = true;
    options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ";
});
builder.Logging.AddFilter((category, logLevel) =>
{
    // В stdout контейнера должны попадать только сообщения, которые явно пишет код CandidateService.
    // ASP.NET Core, Kestrel, HostLifetime и HttpClientFactory тоже используют ILogger, но их категории не включены в этот список.
    var isApplicationLog = category is
        nameof(PaymentDispatcher) or
        nameof(ProviderClient) or
        nameof(SqliteStore);

    return isApplicationLog && logLevel >= LogLevel.Information;
});

// SqliteStore является singleton, потому что он не хранит открытое соединение: на каждый
// запрос открывается отдельное SQLite connection с включенными PRAGMA-настройками.
builder.Services.AddSingleton<SqliteStore>();

// DispatchQueue связывает HTTP submit endpoint и фоновый dispatcher внутри процесса.
builder.Services.AddSingleton<DispatchQueue>();

// PaymentDispatcher отвечает за отложенную отправку платежей провайдеру после commit-а
// транзакции submit, а также подбирает незавершенные PROCESSING операции после рестарта.
builder.Services.AddHostedService<PaymentDispatcher>();

// ProviderClient создается через HttpClientFactory, чтобы централизованно настроить базовый адрес
// провайдера и не создавать HttpClient вручную в бизнес-коде.
builder.Services.AddHttpClient<ProviderClient>((serviceProvider, client) =>
{
    var configuration = serviceProvider.GetRequiredService<IConfiguration>();
    var providerUrl = RequiredConfiguration.GetValue(configuration, "PROVIDER_URL");
    client.BaseAddress = new Uri(providerUrl.TrimEnd('/') + "/", UriKind.Absolute);
    client.Timeout = TimeSpan.FromSeconds(10);
});

var app = builder.Build();

// Инициализация схемы выполняется до старта обработки запросов, чтобы endpoints и dispatcher
// всегда работали с готовыми таблицами.
await app.Services.GetRequiredService<SqliteStore>().InitializeAsync(app.Lifetime.ApplicationStopping);

// Все маршруты вынесены в extension method, чтобы Program.cs оставался только bootstrap-файлом.
app.MapCandidateEndpoints();

await app.RunAsync();

/// <summary>
/// Публичный технический тип, по которому интеграционные тесты ASP.NET Core находят точку входа приложения.
/// На поведение сервиса при запуске этот тип не влияет.
/// </summary>
public partial class Program;
