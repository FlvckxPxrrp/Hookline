namespace Hookline.Domain.Entities
{
    public class DeliveryJob
    {
        public Guid Id { get; set; }
        public Guid EventId { get; set; }
        public Guid SubscriberId{ get; set; }
        public string Status { get; set; } = default!;
        public DateTime CreatedAt { get; set; }
        public DateTime? CompletedAt { get; set; }

        public IncomingEvent Event { get; set; } = default!;
    }
}
