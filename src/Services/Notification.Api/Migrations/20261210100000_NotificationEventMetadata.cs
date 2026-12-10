using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Notification.Api.Migrations;

public partial class NotificationEventMetadata : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>("EventId", "Notifications", "uniqueidentifier", nullable: true);
        migrationBuilder.AddColumn<string>("CorrelationId", "Notifications", "nvarchar(128)", maxLength: 128, nullable: true);
        migrationBuilder.AddColumn<string>("Link", "Notifications", "nvarchar(300)", maxLength: 300, nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("EventId", "Notifications");
        migrationBuilder.DropColumn("CorrelationId", "Notifications");
        migrationBuilder.DropColumn("Link", "Notifications");
    }
}
