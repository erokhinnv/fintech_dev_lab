# Fintech Dev Lab Internship Entry Task 2

Решение на C# / .NET 10 для задания «Платёж прошёл? Докажи».

## Запуск

```bash
docker compose up --build
```

## Тесты

В решении есть `tests/CandidateService.Tests` - xUnit-проект с модульными и интеграционными тестами.

Запустить все тесты:

```bash
dotnet test fintech_dev_lab.sln -c Release
```

Запустить тесты со сбором покрытия строк и веток:

```bash
dotnet test tests/CandidateService.Tests/CandidateService.Tests.csproj -c Release --collect:"XPlat Code Coverage"
```

## Конфигурация

Приложение ожидает эти значения из конфигурации или переменных окружения и не задает для них значения по умолчанию в коде:

- `ASPNETCORE_URLS` - адрес и порт, на которых Kestrel слушает HTTP-запросы; задан в `Dockerfile` и повторен в `compose.yaml`, чтобы явно зафиксировать настройки запуска через Compose.
- `SQLITE_PATH` - путь к SQLite-файлу базы данных; задан в `Dockerfile` и `compose.yaml`.
- `PROVIDER_URL` - базовый адрес provider-simulator; задан в `compose.yaml`.

Сервис кандидата слушает `http://localhost:8080`, provider-simulator доступен на `http://localhost:8081`.
Данные сервиса хранятся в SQLite-файле `/data/candidate.db` внутри volume `candidate-data`, поэтому переживают пересоздание контейнера без удаления volume.

## Сквозной сценарий

Проверка готовности:

```bash
curl -i http://localhost:8080/health
```

Создать операцию:

```bash
curl -i -X POST http://localhost:8080/operations \
  -H "Content-Type: application/json" \
  -d '{"operationId":"operation-123","amount":"1000.00","currency":"RUB","description":"Оплата заказа"}'
```

Надёжно запланировать отправку:

```bash
curl -i -X POST http://localhost:8080/operations/operation-123/submit
```

Проверить состояние:

```bash
curl -i http://localhost:8080/operations/operation-123
```

Посмотреть историю:

```bash
curl -i http://localhost:8080/operations/operation-123/events
```

Повторные `submit` для той же операции возвращают текущее состояние и не создают новое намерение:

```bash
curl -i -X POST http://localhost:8080/operations/operation-123/submit
```

Пример конкурентного запуска `submit`:

```bash
seq 1 10 | xargs -I{} -P10 curl -s -o /dev/null -w "%{http_code}\n" \
  -X POST http://localhost:8080/operations/operation-123/submit
```

## Поведение

- `POST /operations` создаёт операцию в статусе `CREATED`; повторный `operationId` возвращает `409`.
- Первый `POST /operations/{id}/submit` одной транзакцией переводит операцию в `PROCESSING` и пишет событие, а HTTP-вызов провайдера выполняется после коммита.
- Провайдер вызывается через `POST {PROVIDER_URL}/payments` с `Idempotency-Key` и `X-Correlation-ID`, равными `operationId`.
- Ответ `202 Accepted` от провайдера сохраняет `providerPaymentId`, но не переводит операцию в финальный статус.
- Финальный статус устанавливается только callback-квитанцией `POST /receipts`.
- Повторная квитанция не создаёт повторный переход.
- Поздняя квитанция с противоположным результатом получает `204`, фиксируется событием `RECEIPT_IGNORED` и не меняет финальный статус.
- Квитанция с другим `providerPaymentId` после связывания операции с платежом возвращает `409`.
- После старта сервис автоматически находит операции в `PROCESSING` и повторяет отправку с прежним `Idempotency-Key`.
