using Microsoft.EntityFrameworkCore;

namespace SriCare.CustomerService;

public sealed class CustomerDbContext(DbContextOptions<CustomerDbContext> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Subscriber> Subscribers => Set<Subscriber>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Customer>(entity =>
        {
            entity.Property(x => x.FirstName).HasMaxLength(80);
            entity.Property(x => x.LastName).HasMaxLength(80);
            entity.Property(x => x.Email).HasMaxLength(254);
            entity.HasMany(x => x.Subscribers).WithOne(x => x.Customer).HasForeignKey(x => x.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<Subscriber>(entity =>
        {
            entity.Property(x => x.MobileNumber).HasMaxLength(12);
            entity.Property(x => x.AccountNumber).HasMaxLength(32);
            entity.HasIndex(x => x.MobileNumber).IsUnique();
            entity.HasIndex(x => x.AccountNumber).IsUnique();
        });
    }
}

