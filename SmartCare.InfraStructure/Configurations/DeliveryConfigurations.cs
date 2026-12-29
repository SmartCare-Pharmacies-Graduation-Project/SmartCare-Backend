using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartCare.Domain.Entities;

namespace SmartCare.InfraStructure.Configurations
{
    public class DeliveryConfigurations : IEntityTypeConfiguration<Delivery>
    {
        public void Configure(EntityTypeBuilder<Delivery> builder)
        {
            builder.HasKey(x => x.Id);
            builder.HasMany(x => x.Orders)
                   .WithOne(o => o.Delivery)
                   .HasForeignKey(o => o.DeliveryId)
                   .OnDelete(DeleteBehavior.SetNull);

            // Defaults apply to drivers that already exist when the migration runs.
            builder.Property(x => x.MaxActiveOrders).HasDefaultValue(2);
            builder.Property(x => x.CashLimit).HasColumnType("decimal(18,2)").HasDefaultValue(3000m);
            builder.Property(x => x.CashInHand).HasColumnType("decimal(18,2)").IsConcurrencyToken();
            // Only these are tokens: a rowversion would clash with every GPS ping.
            builder.Property(x => x.ShiftStatus).IsConcurrencyToken();
            builder.Property(x => x.IsSuspended).IsConcurrencyToken();
            builder.Property(x => x.SuspensionReason).HasMaxLength(500);
            builder.Property(x => x.VehiclePlate).HasMaxLength(20);
        }
    }

    public class DeliveryAssignmentConfiguration : IEntityTypeConfiguration<DeliveryAssignment>
    {
        public void Configure(EntityTypeBuilder<DeliveryAssignment> builder)
        {
            builder.ToTable("DeliveryAssignments");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).ValueGeneratedNever();
            builder.Property(x => x.RowVersion).IsRowVersion();
            builder.Property(x => x.Note).HasMaxLength(500);
            builder.Property(x => x.DistanceKm).HasColumnType("decimal(9,2)");
            builder.Property(x => x.DriverEarning).HasColumnType("decimal(18,2)");
            builder.Property(x => x.CashToCollect).HasColumnType("decimal(18,2)");

            builder.HasOne(x => x.Order).WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.NoAction);
            builder.HasOne(x => x.Driver).WithMany().HasForeignKey(x => x.DriverId).OnDelete(DeleteBehavior.NoAction);

            // The database guarantees one live assignment per order, even with several API instances.
            builder.HasIndex(x => x.OrderId).IsUnique().HasFilter("[Status] <= 4");
            builder.HasIndex(x => new { x.DriverId, x.Status });
        }
    }

    public class CashEntryConfiguration : IEntityTypeConfiguration<CashEntry>
    {
        public void Configure(EntityTypeBuilder<CashEntry> builder)
        {
            builder.ToTable("CashEntries");
            builder.Property(x => x.Id).ValueGeneratedNever();
            builder.Property(x => x.Amount).HasColumnType("decimal(18,2)");
            builder.HasIndex(x => new { x.DriverId, x.CreatedAt });
        }
    }

    public class DriverShiftConfiguration : IEntityTypeConfiguration<DriverShift>
    {
        public void Configure(EntityTypeBuilder<DriverShift> builder)
        {
            builder.ToTable("DriverShifts");
            builder.Property(x => x.Id).ValueGeneratedNever();
            builder.HasIndex(x => x.DriverId).IsUnique().HasFilter("[EndedAt] IS NULL");
        }
    }

    public class DriverLocationPingConfiguration : IEntityTypeConfiguration<DriverLocationPing>
    {
        public void Configure(EntityTypeBuilder<DriverLocationPing> builder)
        {
            builder.ToTable("DriverLocationPings");
            builder.HasIndex(x => new { x.DriverId, x.RecordedAt });
        }
    }
}
