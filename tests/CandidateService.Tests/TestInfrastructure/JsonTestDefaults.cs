// Файл: TestInfrastructure/JsonTestDefaults.cs
// Общие JSON-настройки, совпадающие с веб-настройками ASP.NET Core по умолчанию.

using System.Text.Json;

/// <summary>
/// Предоставляет настройки JSON-сериализации для HTTP-интеграционных тестов.
/// </summary>
public static class JsonTestDefaults
{
    /// <summary>
    /// Возвращает веб-настройки System.Text.Json по умолчанию: camelCase-имена и нечувствительное к регистру чтение.
    /// </summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);
}
