using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using WalletFlow.Domain.Entities;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;

namespace WalletFlow.Infrastructure.Persistence
{
    public class WalletDbContext : IdentityDbContext<WalletUser>
    {
        public const string UtcIsoDateTimeOffsetFormat = "yyyy-MM-ddTHH:mm:ss.fffffffZ";

        private static readonly ValueConverter<DateTimeOffset, string> UtcIsoDateTimeOffsetConverter = new(
            value => ToUtcIsoString(value),
            value => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal));

        public static string ToUtcIsoString(DateTimeOffset value) =>
            value.ToUniversalTime().ToString(UtcIsoDateTimeOffsetFormat, CultureInfo.InvariantCulture);

        public WalletDbContext(DbContextOptions<WalletDbContext> options) : base(options)
        {
        }

        public DbSet<Transacao> Transacoes { get; set; }
        public DbSet<MonthlyReportDelivery> MonthlyReportDeliveries { get; set; }
        public DbSet<OrcamentoMensal> OrcamentosMensais { get; set; }

        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);

            builder.Entity<Transacao>()
                .Property(transacao => transacao.DataCadastro)
                .HasConversion(UtcIsoDateTimeOffsetConverter);
            builder.Entity<Transacao>().HasIndex(transacao => new { transacao.UserId, transacao.Id });
            builder.Entity<Transacao>().HasIndex(transacao => new { transacao.UserId, transacao.DataCadastro });
            builder.Entity<Transacao>().HasIndex(transacao => transacao.DataCadastro);
            builder.Entity<Transacao>()
                .HasOne<WalletUser>()
                .WithMany()
                .HasForeignKey(transacao => transacao.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<MonthlyReportDelivery>()
                .HasIndex(delivery => new { delivery.UserId, delivery.Year, delivery.Month })
                .IsUnique();
            builder.Entity<MonthlyReportDelivery>()
                .Property(delivery => delivery.Status)
                .HasMaxLength(16)
                .HasDefaultValue(MonthlyReportDeliveryStatus.Sent);
            builder.Entity<MonthlyReportDelivery>()
                .Property(delivery => delivery.AttemptCount)
                .HasDefaultValue(1);
            builder.Entity<MonthlyReportDelivery>()
                .Property(delivery => delivery.LastError)
                .HasMaxLength(500);
            builder.Entity<MonthlyReportDelivery>()
                .HasOne<WalletUser>()
                .WithMany()
                .HasForeignKey(delivery => delivery.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<OrcamentoMensal>()
                .HasIndex(item => new { item.UserId, item.Ano, item.Mes })
                .IsUnique();
            builder.Entity<OrcamentoMensal>()
                .Property(item => item.Limite)
                .HasPrecision(11, 2);
            builder.Entity<OrcamentoMensal>()
                .Property(item => item.Percentual)
                .HasPrecision(5, 2);
            builder.Entity<OrcamentoMensal>()
                .HasOne<WalletUser>()
                .WithMany()
                .HasForeignKey(item => item.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        }
    }
}
