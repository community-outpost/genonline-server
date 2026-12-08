using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GenOnlineService.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class ModeratorStats : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // the roles that read the whole audit log may also read its counts per staff member
            migrationBuilder.Sql("INSERT INTO role_permissions (role, permission) SELECT role, 'moderation.stats' FROM role_permissions WHERE permission = 'audit.read'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM role_permissions WHERE permission = 'moderation.stats'");
        }
    }
}
