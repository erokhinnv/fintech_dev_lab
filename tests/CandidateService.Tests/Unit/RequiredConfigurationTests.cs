// Файл: Unit/RequiredConfigurationTests.cs
// Модульные тесты вспомогательного класса обязательных конфигурационных значений.

using Microsoft.Extensions.Configuration;

/// <summary>
/// Проверяет, что RequiredConfiguration не подставляет кодовые значения по умолчанию.
/// </summary>
public sealed class RequiredConfigurationTests
{
    /// <summary>
    /// Возвращает значение, если обязательный ключ присутствует и не пустой.
    /// </summary>
    [Fact]
    public void GetValue_ReturnsConfiguredValue()
    {
        var configuration = CreateConfiguration(("SQLITE_PATH", "/data/candidate.db"));

        var value = RequiredConfiguration.GetValue(configuration, "SQLITE_PATH");

        Assert.Equal("/data/candidate.db", value);
    }

    /// <summary>
    /// Бросает исключение, если обязательного ключа нет в конфигурации.
    /// </summary>
    [Fact]
    public void GetValue_ThrowsWhenValueIsMissing()
    {
        var configuration = CreateConfiguration();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            RequiredConfiguration.GetValue(configuration, "SQLITE_PATH"));

        Assert.Contains("SQLITE_PATH", exception.Message);
        Assert.DoesNotMatch(@"\p{IsCyrillic}", exception.Message);
    }

    /// <summary>
    /// Бросает исключение, если обязательный ключ задан пустой строкой или пробелами.
    /// </summary>
    /// <param name="value">Пустое или пробельное значение конфигурации.</param>
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void GetValue_ThrowsWhenValueIsBlank(string value)
    {
        var configuration = CreateConfiguration(("PROVIDER_URL", value));

        var exception = Assert.Throws<InvalidOperationException>(() =>
            RequiredConfiguration.GetValue(configuration, "PROVIDER_URL"));

        Assert.Contains("PROVIDER_URL", exception.Message);
        Assert.DoesNotMatch(@"\p{IsCyrillic}", exception.Message);
    }

    /// <summary>
    /// Создает in-memory конфигурацию для unit-тестов без обращения к реальным переменным окружения.
    /// </summary>
    /// <param name="values">Набор пар ключ-значение для конфигурации.</param>
    /// <returns>Тестовая конфигурация.</returns>
    private static IConfiguration CreateConfiguration(params (string Key, string? Value)[] values)
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(item => item.Key, item => item.Value))
            .Build();
    }
}
