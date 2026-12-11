using FTELMarket.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FTELMarket.Infrastructure.Configurations;

public class InsertBenchItemConfiguration : IEntityTypeConfiguration<InsertBenchItem>
{
    public void Configure(EntityTypeBuilder<InsertBenchItem> builder)
    {
        builder.ToTable("InsertBenchItems");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Label)
            .IsRequired()
            .HasMaxLength(200);

        builder.Property(x => x.Value)
            .HasPrecision(18, 2);
    }
}
