using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GenOnlineService.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class SanctionWarning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // a role that may kick may warn, so no moderator loses the lighter step
            migrationBuilder.Sql("INSERT INTO role_permissions (role, permission) SELECT role, 'moderation.warn' FROM role_permissions WHERE permission = 'moderation.kick'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM role_permissions WHERE permission = 'moderation.warn'");
        }
    }
}
