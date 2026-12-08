# Hookline

Сервис приёма и доставки вебхуков: принимает события от внешних систем (например, GitHub),
хранит их в PostgreSQL и доставляет подписчикам с повторами и карантином (DLQ).

Проект учебный, но построен по «взрослым» правилам: транзакционный outbox, идемпотентность,
at-least-once доставка, ограничение попыток и dead letter queue.

## Зачем

Доставка вебхука — это два независимых действия: сохранить событие и отправить его наружу.
Между ними всё может упасть. Если отправлять сразу из HTTP-запроса, при откате транзакции
подписчик получит событие, которого нет в базе; если отправлять после коммита, при падении
событие останется в базе и никогда не уйдёт. Hookline решает это паттерном **outbox**:
событие и задание на публикацию пишутся одной транзакцией, а брокер получает сообщение
из отдельного воркера.

## Стек

- .NET 9, ASP.NET Core Web API
- EF Core 9 + Npgsql
- PostgreSQL 17
- RabbitMQ (RabbitMQ.Client 7) — основной обменник, retry-очередь с TTL, DLQ
- xUnit, Moq — тесты
- Swagger, health checks (`/health`)

## Структура решения

| Проект | Назначение |
|---|---|
| `Hookline.Domain` | сущности: IncomingEvent, DeliveryAttempt, Subscriber, OutboxMessages |
| `Hookline.Application` | DTO, интерфейсы сервисов, классификатор результата доставки |
| `Hookline.Infrastructure` | EF Core, воркеры outbox и консьюмера, HTTP-доставка, валидаторы |
| `Hookline.Api` | контроллеры, DI, настройка приложения |

## Архитектура

```text
POST /api/webhooks/{source}
   │  проверка HMAC-подписи (для source=github)
   │  ключ идемпотентности: X-GitHub-Delivery, иначе SHA-256 от тела
   │  быстрая проверка дубликата по (source, externalId)
   │  INSERT incoming_events + INSERT outbox(EventCreated)  ← одна транзакция
   ▼
OutboxPublisherWorker ──► webhook_exchange ──► webhook_delivery_queue
   │                        ▲
   │                        │ dlx (TTL 30 c)
   └──► webhook_retry_exchange ──► webhook_retry_queue
   └──► webhook_dlq_exchange  ──► webhook_dlq_queue        (карантин)
                                   ▼
                    RabbitMqConsumerWorker: HTTP-доставка подписчикам,
                    запись попыток, решение о повторе или провале
```

## Как это работает

1. **Приём.** Подпись проверяется до любого обращения к базе. Ключ идемпотентности
   вычисляется детерминированно: заголовок отправителя, а если его нет — хеш тела.
2. **Дедупликация.** Быстрая проверка отсекает обычные повторы, а гонку параллельных
   запросов ловит уникальный индекс `(Source, ExternalId)`: нарушение `23505`
   перехватывается и превращается в идемпотентный ответ `duplicate: true`.
3. **Outbox.** Событие и задание на публикацию сохраняются одним `SaveChanges`.
   Отдельный воркер раз в 2 секунды публикует необработанные записи и помечает их
   `Processed`.
4. **Доставка.** Консьюмер получает `EventCreated`, находит активных подписчиков источника,
   вызывает каждого и классифицирует результат: `Success`, `Retry` (5xx и timeout) или
   `PermanentFailure` (4xx и прочее).
5. **Повтор.** При `Retry` создаётся outbox-запись `DeliveryRetry`, которая уходит в
   retry-очередь с TTL 30 секунд и через DLX возвращается в основной обменник.
   Задержку задаёт брокер, приложение её не считает.
6. **Лимит и DLQ.** На пару (событие, подписчик) даётся 5 попыток. Исчерпали или получили
   `PermanentFailure` — событие помечается `Failed`, а в outbox кладётся `DeliveryDead`
   для карантина.
7. **Терминальные статусы.** Событие в статусе `Delivered` или `Failed` больше не
   обрабатывается: «хвостовые» сообщения из retry-очереди подтверждаются и пропускаются.

## Гарантии и семантика

- **At-least-once.** Система гарантирует доставку не реже одного раза. Падение между
  `SaveChanges` и `ack` приводит к повторной обработке сообщения — это осознанный выбор:
  дубликат лечится идемпотентностью, потеря — нет.
- **Атомарность.** «Попытка завершилась неудачей» и «повтор запланирован» пишутся
  одной транзакцией, поэтому половинчатых состояний нет.
- **Идемпотентность приёма.** Повторный вебхук с тем же `(source, externalId)` не создаёт
  второе событие и вторую доставку.
- **Ограниченное число повторов.** После лимита событие переходит в `Failed`, сообщение
  уходит в DLQ и не циркулирует бесконечно.

## Модель данных

| Таблица | Ключевые поля |
|---|---|
| `incoming_events` | `Id`, `Source`, `ExternalId`, `EventType`, `Headers` (jsonb), `Payload` (jsonb), `ReceivedAt`, `Status`, `NextRetryAt`, `LockedUntil`. Уникальный индекс `(Source, ExternalId)` |
| `DeliveryAttempts` | `EventId`, `SubscriberId`, `AttemptNumber`, `Status`, `ResponseCode`, `Error`, `CreatedAt`, `CompletedAt` |
| `OutboxMessages` | `Id`, `MessageType` (`EventCreated` / `DeliveryRetry` / `DeliveryDead`), `Payload` (jsonb), `Processed`, `CreatedAt`, `ProcessedAt` |
| `Subscribers` | `Id`, `Name`, `Url`, `Secret`, `Source`, `IsActive` |

Статусы события: `Received → Processing → Delivered | Pending → … → Failed`.

## API

| Метод | Путь | Назначение |
|---|---|---|
| `POST` | `/api/webhooks/{source}` | приём вебхука; ответ `202` с `eventId` и `duplicate` |
| `GET` | `/api/events?page=1&pageSize=10` | список событий с пагинацией |
| `GET` | `/api/events/{id}` | событие с историей попыток |
| `POST` | `/api/events/{id}/retry` | повторная доставка события |
| `GET` | `/api/statistics` | счётчики по статусам |
| — | `/health` | проверка доступности PostgreSQL |

CRUD подписчиков: `/api/subscribers`.

## Запуск

Нужны PostgreSQL и RabbitMQ. RabbitMQ поднимается из `docker-compose.yml`:

```bash
docker compose up -d          # rabbitmq, панель на http://localhost:15672 (guest/guest)
```

PostgreSQL — отдельно; строка подключения в `Hookline.Api/appsettings.Development.json`.

Секрет для проверки подписи хранится в user-secrets, а не в репозитории:

```bash
dotnet user-secrets set "GitHub:WebhookSecret" "<secret>" --project Hookline.Api
```

Миграции и запуск:

```bash
dotnet ef database update --project Hookline.Infrastructure --startup-project Hookline.Api
dotnet run --project Hookline.Api --launch-profile http
```

Swagger: `http://localhost:5226/swagger`.

## Проверка вручную

```powershell
# создаём подписчика
$sub = @{ name = "local"; url = "http://localhost:9000/hook"; secret = "s3cr3t"; source = "test" } |
       ConvertTo-Json
Invoke-RestMethod -Method Post -Uri http://localhost:5226/api/subscribers -Body $sub -ContentType application/json

# отправляем событие дважды — второй раз должен вернуться duplicate: true
$body = '{"zen":"hello"}'
Invoke-RestMethod -Method Post -Uri http://localhost:5226/api/webhooks/test -Body $body -ContentType application/json
Invoke-RestMethod -Method Post -Uri http://localhost:5226/api/webhooks/test -Body $body -ContentType application/json
```

Подписчик, отвечающий `500`, получает до 5 попыток с интервалом ~30 секунд; после лимита
событие становится `Failed`, а сообщение уходит в `webhook_dlq_queue`.

## Известные ограничения

Это честный список, а не реклама: проект в развитии.

- **Нет fan-out:** доставка идёт циклом по всем подписчикам в одном сообщении, поэтому
  один упавший подписчик тянет за собой остальных. В планах — отдельное задание доставки
  на каждого подписчика.
- **Маршрутизация `DeliveryDead` в DLQ сейчас исправляется:** сообщение уходит не в тот
  exchange (см. `OutboxPublisherWorker`).
- **Нет автотестов** — следующий шаг после fan-out.
- **Нет publisher confirms:** публикация и пометка `Processed` не атомарны, возможны дубли.
- **`LockedUntil` не сохраняется до начала обработки**, поэтому не защищает от параллельной
  обработки одного события.
- **`GET /api/statistics`:** процент успеха считается целочисленным делением и всегда
  равен 0 или 100.
- **Ключ идемпотентности по хешу тела** склеивает одинаковые тела от одного источника —
  это осознанный компромисс для источников без идентификатора доставки.

## Дальше в планах

1. Задание доставки на каждого подписчика (fan-out) и независимые повторы.
2. Автотесты (xUnit) и GitHub Actions.
3. Backoff с jitter вместо фиксированных 30 секунд, переход на circuit breaker.
4. Publisher confirms и метрики (Prometheus).
