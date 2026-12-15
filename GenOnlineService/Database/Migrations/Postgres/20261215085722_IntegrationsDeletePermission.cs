using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GenOnlineService.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class IntegrationsDeletePermission : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // partners are called integrations now: the permission keeps its holders under the new name, in roles, service accounts and tokens
            Rename(migrationBuilder, "partners.delete", "integrations.delete");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            Rename(migrationBuilder, "integrations.delete", "partners.delete");
        }

        private static void Rename(MigrationBuilder migrationBuilder, string from, string to)
        {
            migrationBuilder.Sql($"UPDATE role_permissions SET permission = '{to}' WHERE permission = '{from}'");
            migrationBuilder.Sql($"UPDATE service_account_permissions SET permission = '{to}' WHERE permission = '{from}'");
            // a token's scopes are one string, split on spaces or commas
            string scope = from.Replace(".", @"\.");
            migrationBuilder.Sql($@"UPDATE api_tokens SET scopes = regexp_replace(scopes, '(^|[ ,]){scope}(?=$|[ ,])', '\1{to}', 'g') WHERE scopes ~ '(^|[ ,]){scope}($|[ ,])'");
        }
    }
}
