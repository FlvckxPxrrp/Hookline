using Hookline.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Hookline.Infrastructure.Persistence
{
    public class AppDbContext : DbContext
    {
        public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

        public DbSet<IncomingEvent> IncomingEvents { get; set; }
        public DbSet<Subscriber> Subscribers { get; set; }
        public DbSet<DeliveryAttempt> DeliveryAttempts { get; set; }
        public DbSet<OutboxMessages> OutboxMessages { get; set; }
        public DbSet<DeliveryJob> DeliveryJobs { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
        }
    }
}
