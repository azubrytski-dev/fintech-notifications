using System;
using Fintech.Notifications.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Fintech.Notifications.Api.Migrations
{
    [DbContext(typeof(AppDbContext))]
    [Migration("20261208073224_InitialSimpleSchema")]
    partial class InitialSimpleSchema
    {
        protected override void BuildTargetModel(ModelBuilder modelBuilder)
        {
#pragma warning disable 612, 618
            modelBuilder
                .HasAnnotation("ProductVersion", "10.0.15")
                .HasAnnotation("Relational:MaxIdentifierLength", 63);

            NpgsqlModelBuilderExtensions.UseIdentityByDefaultColumns(modelBuilder);

            modelBuilder.Entity("Fintech.Notifications.Api.Models.Customer", b =>
                {
                    b.Property<int>("Id")
                        .ValueGeneratedOnAdd()
                        .HasColumnType("integer");

                    NpgsqlPropertyBuilderExtensions.UseIdentityByDefaultColumn(b.Property<int>("Id"));

                    b.Property<decimal>("Amount")
                        .HasPrecision(18, 2)
                        .HasColumnType("numeric(18,2)");

                    b.Property<string>("CreditNumber")
                        .IsRequired()
                        .HasMaxLength(100)
                        .HasColumnType("character varying(100)");

                    b.Property<DateOnly>("DueDate")
                        .HasColumnType("date");

                    b.Property<string>("Name")
                        .IsRequired()
                        .HasMaxLength(200)
                        .HasColumnType("character varying(200)");

                    b.Property<string>("PhoneNumber")
                        .IsRequired()
                        .HasMaxLength(16)
                        .HasColumnType("character varying(16)");

                    b.HasKey("Id");

                    b.HasIndex("CreditNumber")
                        .IsUnique();

                    b.ToTable("Customers", null, t =>
                        {
                            t.HasCheckConstraint("CK_Customers_Amount", "\"Amount\" >= 0");

                            t.HasCheckConstraint("CK_Customers_RequiredText", "length(trim(\"CreditNumber\")) > 0 AND length(trim(\"Name\")) > 0 AND length(trim(\"PhoneNumber\")) > 0");
                        });

                    b.HasData(
                        new
                        {
                            Id = 1,
                            Amount = 125.50m,
                            CreditNumber = "CR-001",
                            DueDate = new DateOnly(2030, 1, 15),
                            Name = "Alex Example",
                            PhoneNumber = "+12025550101"
                        },
                        new
                        {
                            Id = 2,
                            Amount = 280m,
                            CreditNumber = "CR-002",
                            DueDate = new DateOnly(2030, 2, 20),
                            Name = "Sam Sample",
                            PhoneNumber = "+12025550102"
                        });
                });

            modelBuilder.Entity("Fintech.Notifications.Api.Models.SmsMessage", b =>
                {
                    b.Property<Guid>("Id")
                        .ValueGeneratedOnAdd()
                        .HasColumnType("uuid");

                    b.Property<string>("Body")
                        .IsRequired()
                        .HasMaxLength(1600)
                        .HasColumnType("character varying(1600)");

                    b.Property<DateTime>("CreatedAt")
                        .HasColumnType("timestamp with time zone");

                    b.Property<int>("CustomerId")
                        .HasColumnType("integer");

                    b.Property<DateTime?>("ProcessedAt")
                        .HasColumnType("timestamp with time zone");

                    b.Property<string>("ProviderMessageId")
                        .HasMaxLength(128)
                        .HasColumnType("character varying(128)");

                    b.Property<string>("ProviderResponse")
                        .HasColumnType("text");

                    b.Property<string>("Recipient")
                        .IsRequired()
                        .HasMaxLength(16)
                        .HasColumnType("character varying(16)");

                    b.Property<string>("Status")
                        .IsRequired()
                        .HasMaxLength(20)
                        .HasColumnType("character varying(20)");

                    b.Property<int>("TemplateId")
                        .HasColumnType("integer");

                    b.HasKey("Id");

                    b.HasIndex("TemplateId");

                    b.HasIndex("CustomerId", "CreatedAt");

                    b.ToTable("SmsMessages", null, t =>
                        {
                            t.HasCheckConstraint("CK_SmsMessages_Status", "\"Status\" IN ('Pending', 'Accepted', 'Failed', 'Unknown')");
                        });
                });

            modelBuilder.Entity("Fintech.Notifications.Api.Models.SmsTemplate", b =>
                {
                    b.Property<int>("Id")
                        .ValueGeneratedOnAdd()
                        .HasColumnType("integer");

                    NpgsqlPropertyBuilderExtensions.UseIdentityByDefaultColumn(b.Property<int>("Id"));

                    b.Property<string>("Body")
                        .IsRequired()
                        .HasMaxLength(1600)
                        .HasColumnType("character varying(1600)");

                    b.Property<string>("Type")
                        .IsRequired()
                        .HasMaxLength(20)
                        .HasColumnType("character varying(20)");

                    b.HasKey("Id");

                    b.HasIndex("Type")
                        .IsUnique();

                    b.ToTable("SmsTemplates", null, t =>
                        {
                            t.HasCheckConstraint("CK_SmsTemplates_Type", "\"Type\" IN ('Reminder', 'PaymentNotice', 'Termination')");
                        });

                    b.HasData(
                        new
                        {
                            Id = 1,
                            Body = "Hello {Name}, reminder: {Amount} is due on {DueDate} for credit {CreditNumber}.",
                            Type = "Reminder"
                        },
                        new
                        {
                            Id = 2,
                            Body = "Hello {Name}, please pay {Amount} for credit {CreditNumber}, due on {DueDate}.",
                            Type = "PaymentNotice"
                        },
                        new
                        {
                            Id = 3,
                            Body = "Hello {Name}, termination notice for credit {CreditNumber}: outstanding {Amount}, due on {DueDate}.",
                            Type = "Termination"
                        });
                });

            modelBuilder.Entity("Fintech.Notifications.Api.Models.SmsMessage", b =>
                {
                    b.HasOne("Fintech.Notifications.Api.Models.Customer", null)
                        .WithMany()
                        .HasForeignKey("CustomerId")
                        .OnDelete(DeleteBehavior.Restrict)
                        .IsRequired();

                    b.HasOne("Fintech.Notifications.Api.Models.SmsTemplate", null)
                        .WithMany()
                        .HasForeignKey("TemplateId")
                        .OnDelete(DeleteBehavior.Restrict)
                        .IsRequired();
                });
#pragma warning restore 612, 618
        }
    }
}
