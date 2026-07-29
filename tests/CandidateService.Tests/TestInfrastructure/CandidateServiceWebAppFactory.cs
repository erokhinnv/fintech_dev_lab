// Файл: TestInfrastructure/CandidateServiceWebAppFactory.cs
// ASP.NET Core узел приложения в памяти для интеграционных тестов маршрутов и фонового диспетчера.

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

/// <summary>
/// Запускает candidate-service на TestServer с изолированной SQLite-БД и заглушечным провайдером.
/// </summary>
public sealed class CandidateServiceWebAppFactory : WebApplicationFactory<Program>
{
    // Флаг позволяет одним тестам отключать фоновую отправку, а другим проверять PaymentDispatcher сквозным образом.
    private readonly bool _enableDispatcher;

    // У каждого тестового узла приложения своя директория БД, поэтому тесты не делят состояние между собой.
    private readonly string _directory;

    /// <summary>
    /// Создает фабрику для одного интеграционного теста.
    /// </summary>
    /// <param name="enableDispatcher">Нужно ли оставлять PaymentDispatcher включенным.</param>
    public CandidateServiceWebAppFactory(bool enableDispatcher = false)
    {
        _enableDispatcher = enableDispatcher;
        _directory = Path.Combine(Path.GetTempPath(), "CandidateServiceWebTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>
    /// Возвращает заглушечный обработчик провайдера, который использует ProviderClient.
    /// </summary>
    public RecordingHttpMessageHandler ProviderHandler { get; } = new();

    /// <summary>
    /// Настраивает тестовую конфигурацию и заменяет внешние вызовы провайдера заглушечным обработчиком.
    /// </summary>
    /// <param name="builder">Сборщик веб-узла, созданный WebApplicationFactory.</param>
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureAppConfiguration((_, configurationBuilder) =>
        {
            configurationBuilder.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SQLITE_PATH"] = Path.Combine(_directory, "candidate.db"),
                ["PROVIDER_URL"] = "http://provider.test/"
            });
        });

        builder.ConfigureTestServices(services =>
        {
            if (!_enableDispatcher)
            {
                var dispatcherDescriptor = services.FirstOrDefault(descriptor =>
                    descriptor.ServiceType == typeof(IHostedService) &&
                    descriptor.ImplementationType == typeof(PaymentDispatcher));

                if (dispatcherDescriptor is not null)
                {
                    services.Remove(dispatcherDescriptor);
                }
            }

            services.RemoveAll<ProviderClient>();
            services.AddSingleton(serviceProvider =>
            {
                var client = new HttpClient(ProviderHandler)
                {
                    BaseAddress = new Uri("http://provider.test/")
                };

                return new ProviderClient(
                    client,
                    serviceProvider.GetRequiredService<ILogger<ProviderClient>>());
            });
        });
    }

    /// <summary>
    /// Останавливает узел приложения в памяти и удаляет его временные SQLite-файлы.
    /// </summary>
    /// <param name="disposing">true, если метод вызван из Dispose.</param>
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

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
