using FTELMarket.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FTELMarket.Infrastructure.Configurations;

public class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<Customer> builder)
    {
        builder.ToTable("Customers");

        builder.HasKey(c => c.Id);

        builder.Property(c => c.FirstName)
            .IsRequired()
            .HasMaxLength(150);

        builder.Property(c => c.LastName)
            .IsRequired()
            .HasMaxLength(150);

        // Propriété calculée stockée côté PostgreSQL (nom + prénom)
        builder.Property(c => c.FullName)
            .HasComputedColumnSql("\"FirstName\" || ' ' || \"LastName\"", stored: true);

        builder.Property(c => c.Email)
            .IsRequired()
            .HasMaxLength(250);

        builder.Property(c => c.City)
            .IsRequired()
            .HasMaxLength(150);

        builder.HasMany(c => c.Orders)
            .WithOne(o => o.Customer)
            .HasForeignKey(o => o.CustomerId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
    }
}
