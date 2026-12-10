using Hookline.Application.Services;
using Hookline.Domain.Entities;
using Hookline.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion.Internal;

namespace Hookline.Api.Controllers
{
    [ApiController]
    [Route("api/webhooks")]
    public class WebhooksController : ControllerBase
    {
        private readonly ILogger<WebhooksController> _logger;
        private readonly AppDbContext _context;
        private readonly ISignatureValidator _signatureValidator;

        public WebhooksController(ILogger<WebhooksController> logger, AppDbContext context,
            ISignatureValidator signatureValidator) 
        {
            _logger = logger;
            _context = context;
            _signatureValidator = signatureValidator;
        }
        
        [HttpPost("{source}")]
        public async Task<ActionResult> Receive(string source, CancellationToken ct)
        {
            Request.EnableBuffering();

            using var reader = new StreamReader(Request.Body, leaveOpen: true);
            var rawBody = await reader.ReadToEndAsync(ct);

            Request.Body.Position = 0;

            var headers = Request.Headers.ToDictionary(h=>h.Key, h => h.Value.ToString());            

            var eventType = headers.TryGetValue("X-GitHub-Event", out var evtType)
                ? evtType
                : "unknow";

            if (!_signatureValidator.IsValid(source, rawBody, headers))
            {
                _logger.LogWarning("Отклонен вебхук от {Source}: неверная подпись", source);

                return Unauthorized(new { error = "Invalid signature" });
            }

            var externalId = ResolveExternalId(Request.Headers, rawBody);

            var duplicateId = await FindEventIdAsync(source, externalId, ct);

            if(duplicateId is not null)
            {
                _logger.LogInformation("Повторный вебхук от {Source}: externalId={ExternalId}, " +
                    "возвращаю существующее событие {EventId}",source, externalId, duplicateId);

                return Accepted(new { eventId = duplicateId, duplicate = true });
            }

            var incomingEvent = new IncomingEvent
            {
                Id = Guid.NewGuid(),
                Source = source,
                ExternalId = externalId,
                EventType = eventType,
                Headers = JsonSerializer.Serialize(headers),
                Payload = rawBody,
                ReceivedAt = DateTime.UtcNow,
                Status = "Received"
            };
           
            try
            {
                using var transaction = await _context.Database.BeginTransactionAsync(ct);
                _context.IncomingEvents.Add(incomingEvent);

                _logger.LogInformation("Webhook received: source={Source}, eventType={EventType}, " +
                    "externalId={ExternalId}, eventId={EventId}", source, eventType, externalId, incomingEvent.Id);

                var outboxMsg = new OutboxMessages
                {
                    Id = Guid.NewGuid(),
                    MessageType = "EventCreated",
                    Payload = JsonSerializer.Serialize(new { EventId = incomingEvent.Id }),
                    Processed = false,
                    CreatedAt = DateTime.UtcNow
                };

                _context.OutboxMessages.Add(outboxMsg);

                await _context.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            catch(DbUpdateException ex) when (IsUniqueViolation(ex))
            {
                _context.ChangeTracker.Clear();

                var winnerId = await FindEventIdAsync(source, externalId, ct);

                if (winnerId is null)
                    throw;

                _logger.LogInformation("Гонка при приеме вебхука от {Source}: externalId={ExternalId} " +
                    "уже сохранен как {EventId}", source, externalId, winnerId);

                return Accepted(new { eventId = winnerId, duplicate = true });
            }

            return Accepted(new { eventId = incomingEvent.Id, duplicate = false });
        }        

        private static string ResolveExternalId(IHeaderDictionary headers, string rawbody)
        {
            if(headers.TryGetValue("X-GitHub-Delivery", out var deliveryId))
            {
                var value = deliveryId.ToString();

                if (!string.IsNullOrWhiteSpace(value))
                    return value;
            }

            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(rawbody));

            return Convert.ToHexString(hash);            
        }

        private Task<Guid?> FindEventIdAsync(string source, string externalId, CancellationToken ct)
        {
            return _context.IncomingEvents
                .AsNoTracking()
                .Where(e => e.Source == source && e.ExternalId == externalId)
                .Select(e => (Guid?)e.Id)
                .FirstOrDefaultAsync(ct);
        }
        
        private static bool IsUniqueViolation(DbUpdateException ex)
        {
            return ex.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation
            };
        }
    }
}
