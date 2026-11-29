using System.Text.Json;

namespace Hookline.Domain.Entities
{
    public class OutboxMessages
    {
        public Guid Id { get; set; }
        public string MessageType { get; set; }
        public string Payload { get; set; }
        public bool Processed { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime ProcessedAt { get; set; }

        public static OutboxMessages CreateDeliveryRetry(Guid eventId)
        {
            return new OutboxMessages
            {
                Id = Guid.NewGuid(),
                MessageType = "DeliveryRetry",
                Payload = JsonSerializer.Serialize(new { EventId = eventId }),
                Processed = false,
                CreatedAt = DateTime.UtcNow
            };
        }

        public static OutboxMessages CreateDeliveryDead(Guid eventId, int attempts, string? lastError)
        {
            return new OutboxMessages
            {
                Id = Guid.NewGuid(),
                MessageType = "DeliveryDead",
                Payload = JsonSerializer.Serialize(new
                {
                    EventId = eventId,
                    Attempts = attempts,
                    LastError = lastError
                }),
                Processed = false,
                CreatedAt = DateTime.UtcNow
            };
        }
    }
}
