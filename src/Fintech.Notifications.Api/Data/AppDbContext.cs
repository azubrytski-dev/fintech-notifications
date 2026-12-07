using Fintech.Notifications.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Fintech.Notifications.Api.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<SmsTemplate> SmsTemplates => Set<SmsTemplate>();
    public DbSet<SmsMessage> SmsMessages => Set<SmsMessage>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        var customer = model.Entity<Customer>();
        customer.HasIndex(x => x.CreditNumber).IsUnique();
        customer.Property(x => x.CreditNumber).HasMaxLength(100).IsRequired();
        customer.Property(x => x.PhoneNumber).HasMaxLength(16).IsRequired();
        customer.Property(x => x.Name).HasMaxLength(200).IsRequired();
        customer.Property(x => x.Amount).HasPrecision(18, 2);
        customer.ToTable("Customers", t =>
        {
            t.HasCheckConstraint("CK_Customers_Amount", "\"Amount\" >= 0");
            t.HasCheckConstraint("CK_Customers_RequiredText", "length(trim(\"CreditNumber\")) > 0 AND length(trim(\"Name\")) > 0 AND length(trim(\"PhoneNumber\")) > 0");
        });

        var template = model.Entity<SmsTemplate>();
        template.HasIndex(x => x.Type).IsUnique();
        template.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
        template.Property(x => x.Body).HasMaxLength(1600).IsRequired();
        template.ToTable("SmsTemplates", t => t.HasCheckConstraint("CK_SmsTemplates_Type",
            "\"Type\" IN ('Reminder', 'PaymentNotice', 'Termination')"));

        var message = model.Entity<SmsMessage>();
        message.HasOne<Customer>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        message.HasOne<SmsTemplate>().WithMany().HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.Restrict);
        message.HasIndex(x => new { x.CustomerId, x.CreatedAt });
        message.Property(x => x.Recipient).HasMaxLength(16).IsRequired();
        message.Property(x => x.Body).HasMaxLength(1600).IsRequired();
        message.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        message.Property(x => x.ProviderMessageId).HasMaxLength(128);
        message.ToTable("SmsMessages", t => t.HasCheckConstraint("CK_SmsMessages_Status",
            "\"Status\" IN ('Pending', 'Accepted', 'Failed', 'Unknown')"));

        customer.HasData(
            new Customer { Id = 1, CreditNumber = "CR-001", Name = "Alex Example", PhoneNumber = "+12025550101", Amount = 125.50m, DueDate = new DateOnly(2030, 1, 15) },
            new Customer { Id = 2, CreditNumber = "CR-002", Name = "Sam Sample", PhoneNumber = "+12025550102", Amount = 280m, DueDate = new DateOnly(2030, 2, 20) });
        template.HasData(
            new SmsTemplate { Id = 1, Type = TemplateType.Reminder, Body = "Hello {Name}, reminder: {Amount} is due on {DueDate} for credit {CreditNumber}." },
            new SmsTemplate { Id = 2, Type = TemplateType.PaymentNotice, Body = "Hello {Name}, please pay {Amount} for credit {CreditNumber}, due on {DueDate}." },
            new SmsTemplate { Id = 3, Type = TemplateType.Termination, Body = "Hello {Name}, termination notice for credit {CreditNumber}: outstanding {Amount}, due on {DueDate}." });
    }
}
