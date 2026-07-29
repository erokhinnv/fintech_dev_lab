// Файл: Infrastructure/RequiredConfiguration.cs
// Общий вспомогательный класс для обязательных значений конфигурации, которые сервис получает из окружения запуска.

using Microsoft.Extensions.Configuration;

/// <summary>
/// Проверяет наличие обязательных конфигурационных ключей и возвращает их значения без кодовых значений по умолчанию.
/// </summary>
public static class RequiredConfiguration
{
    /// <summary>
    /// Возвращает непустое значение конфигурации или бросает понятную ошибку старта приложения.
    /// </summary>
    /// <param name="configuration">Конфигурация приложения, собранная ASP.NET Core узлом.</param>
    /// <param name="key">Имя обязательного ключа, например SQLITE_PATH или PROVIDER_URL.</param>
    /// <returns>Непустое значение конфигурационного ключа.</returns>
    /// <exception cref="InvalidOperationException">Бросается, если ключ отсутствует или содержит только пробельные символы.</exception>
    public static string GetValue(IConfiguration configuration, string key)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException(
                $"Обязательное значение конфигурации '{key}' не задано. Задайте его через переменные окружения или окружение запуска.");
        }

        return value;
    }
}
