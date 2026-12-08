using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace NotificationService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "notification_templates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    NotificationType = table.Column<string>(type: "text", nullable: false),
                    Channel = table.Column<int>(type: "integer", nullable: false),
                    SubjectTemplate = table.Column<string>(type: "text", nullable: false),
                    ContentTemplate = table.Column<string>(type: "text", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_notification_templates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "notifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                    NotificationType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Channel = table.Column<int>(type: "integer", nullable: false),
                    Recipient = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    Subject = table.Column<string>(type: "text", nullable: false),
                    Content = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    IsRead = table.Column<bool>(type: "boolean", nullable: false),
                    IsSensitive = table.Column<bool>(type: "boolean", nullable: false),
                    Priority = table.Column<int>(type: "integer", nullable: false),
                    AttemptCount = table.Column<int>(type: "integer", nullable: false),
                    LeaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_notifications", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "processed_messages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MessageId = table.Column<Guid>(type: "uuid", nullable: false),
                    MessageType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ProcessedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_processed_messages", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "notification_attempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    NotificationId = table.Column<Guid>(type: "uuid", nullable: false),
                    AttemptNumber = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    FailureReason = table.Column<string>(type: "text", nullable: true),
                    AttemptedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_notification_attempts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_notification_attempts_notifications_NotificationId",
                        column: x => x.NotificationId,
                        principalTable: "notifications",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "notification_templates",
                columns: new[] { "Id", "Channel", "ContentTemplate", "IsActive", "Name", "NotificationType", "SubjectTemplate" },
                values: new object[,]
                {
                    { new Guid("80000000-0000-4000-8000-000000000001"), 1, "Your Sri-Care verification code is {secret}.", true, "Registration verification", "SendOtp", "Registration verification" },
                    { new Guid("80000000-0000-4000-8000-000000000002"), 1, "Your Sri-Care password reset token is {secret}.", true, "Password recovery", "SendPasswordResetNotification", "Password recovery" },
                    { new Guid("80000000-0000-4000-8000-000000000003"), 0, "Hello {name}, your Sri-Care registration is complete.", true, "Welcome to Sri-Care", "CustomerRegistered", "Welcome to Sri-Care" },
                    { new Guid("80000000-0000-4000-8000-000000000004"), 0, "Hello {name}, bill {reference} is ready.", true, "New Sri Tel bill", "BillGenerated", "New Sri Tel bill" },
                    { new Guid("80000000-0000-4000-8000-000000000005"), 0, "Bill {reference} is due soon.", true, "Bill payment reminder", "BillPaymentReminder", "Bill payment reminder" },
                    { new Guid("80000000-0000-4000-8000-000000000006"), 0, "Bill {reference} is overdue.", true, "Overdue bill", "BillOverdue", "Overdue bill" },
                    { new Guid("80000000-0000-4000-8000-000000000007"), 0, "We received your payment for bill {reference}.", true, "Payment confirmation", "PaymentCompleted", "Payment confirmation" },
                    { new Guid("80000000-0000-4000-8000-000000000008"), 0, "Payment {reference} did not complete.", true, "Payment unsuccessful", "PaymentFailed", "Payment unsuccessful" },
                    { new Guid("80000000-0000-4000-8000-000000000009"), 2, "Subscription {reference} is active.", true, "Service activated", "SubscriptionActivated", "Service activated" },
                    { new Guid("80000000-0000-4000-8000-000000000010"), 2, "Subscription {reference} has been deactivated.", true, "Service deactivated", "SubscriptionDeactivated", "Service deactivated" },
                    { new Guid("80000000-0000-4000-8000-000000000011"), 2, "We could not activate subscription {reference}.", true, "Activation unsuccessful", "SubscriptionActivationFailed", "Activation unsuccessful" },
                    { new Guid("80000000-0000-4000-8000-000000000012"), 0, "Service may be disconnected if bill {reference} remains unpaid.", true, "Service disconnection warning", "ServiceDisconnectionWarning", "Service disconnection warning" },
                    { new Guid("80000000-0000-4000-8000-000000000013"), 0, "Service {reference} has been disconnected.", true, "Service disconnected", "ServiceDisconnected", "Service disconnected" },
                    { new Guid("80000000-0000-4000-8000-000000000014"), 2, "Sri Tel reported issue {reference}.", true, "Service issue", "ServiceIssueReported", "Service issue" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_notification_attempts_NotificationId_AttemptNumber",
                table: "notification_attempts",
                columns: new[] { "NotificationId", "AttemptNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_notification_templates_NotificationType_Channel",
                table: "notification_templates",
                columns: new[] { "NotificationType", "Channel" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_notifications_CustomerId_CreatedAt",
                table: "notifications",
                columns: new[] { "CustomerId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_notifications_ExpiresAt",
                table: "notifications",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_notifications_Status_NextAttemptAt_Priority",
                table: "notifications",
                columns: new[] { "Status", "NextAttemptAt", "Priority" });

            migrationBuilder.CreateIndex(
                name: "IX_processed_messages_MessageId",
                table: "processed_messages",
                column: "MessageId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "notification_attempts");

            migrationBuilder.DropTable(
                name: "notification_templates");

            migrationBuilder.DropTable(
                name: "processed_messages");

            migrationBuilder.DropTable(
                name: "notifications");
        }
    }
}
