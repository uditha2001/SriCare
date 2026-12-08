using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NotificationService.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BillPaymentAppliedTemplate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "notification_templates",
                columns: new[] { "Id", "Channel", "ContentTemplate", "IsActive", "Name", "NotificationType", "SubjectTemplate" },
                values: new object[] { new Guid("80000000-0000-4000-8000-000000000015"), 0, "Your payment was applied to bill {reference}. Open Sri-Care to view its balance.", true, "Bill balance updated", "BillPaymentApplied", "Bill balance updated" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "notification_templates",
                keyColumn: "Id",
                keyValue: new Guid("80000000-0000-4000-8000-000000000015"));
        }
    }
}
