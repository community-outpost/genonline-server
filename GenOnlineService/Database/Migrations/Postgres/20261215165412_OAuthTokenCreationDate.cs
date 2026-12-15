using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GenOnlineService.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class OAuthTokenCreationDate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // oauth_tokens holds millions of rows on live: the index is built without blocking writes, outside the migration's
            // transaction. A build stopped part way leaves an invalid index of this name, so it is dropped first.
            migrationBuilder.Sql("DROP INDEX CONCURRENTLY IF EXISTS ix_oauth_tokens_creation_date;", suppressTransaction: true);
            migrationBuilder.Sql("CREATE INDEX CONCURRENTLY ix_oauth_tokens_creation_date ON oauth_tokens (creation_date);", suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX CONCURRENTLY IF EXISTS ix_oauth_tokens_creation_date;", suppressTransaction: true);
        }
    }
}
