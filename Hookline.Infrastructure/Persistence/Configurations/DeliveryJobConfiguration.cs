using Hookline.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Hookline.Infrastructure.Persistence.Configurations
{
    public class DeliveryJobConfiguration : IEntityTypeConfiguration<DeliveryJob>
    {
        public void Configure(EntityTypeBuilder<DeliveryJob> builder)
        {
            builder.ToTable("delivery_jobs");
            builder.HasKey(x => x.Id);

            builder.HasIndex(x => new { x.EventId, x.SubscriberId }).IsUnique();
        }
    }
}
