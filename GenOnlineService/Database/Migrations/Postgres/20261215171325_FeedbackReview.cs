using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GenOnlineService.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class FeedbackReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "reviewed_at",
                table: "feedback_reports",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "reviewed_by",
                table: "feedback_reports",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status",
                table: "feedback_reports",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "open");

            migrationBuilder.CreateIndex(
                name: "ix_feedback_reports_reporter_id_status",
                table: "feedback_reports",
                columns: new[] { "reporter_id", "status" });

            // the roles that read the feedback players send may also keep it or mark it as spam
            migrationBuilder.Sql("INSERT INTO role_permissions (role, permission) SELECT role, 'feedback.review' FROM role_permissions WHERE permission = 'feedback.read' ON CONFLICT DO NOTHING");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM role_permissions WHERE permission = 'feedback.review'");

            migrationBuilder.DropIndex(
                name: "ix_feedback_reports_reporter_id_status",
                table: "feedback_reports");

            migrationBuilder.DropColumn(
                name: "reviewed_at",
                table: "feedback_reports");

            migrationBuilder.DropColumn(
                name: "reviewed_by",
                table: "feedback_reports");

            migrationBuilder.DropColumn(
                name: "status",
                table: "feedback_reports");
        }
    }
}
