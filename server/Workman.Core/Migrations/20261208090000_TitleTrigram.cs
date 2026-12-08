using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Workman.Core.Migrations
{
    /// <summary>
    /// The similar-title hint of <c>work_create</c> (ops-feedback/6) compares the new title with every open title in its
    /// project. A trigram GIN index on <c>item.title</c> lets that comparison, written with pg_trgm's <c>%</c> operator,
    /// read the index instead of computing <c>similarity</c> for every row of a large project.
    /// </summary>
    public partial class TitleTrigram : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "item_title_trgm_idx",
                table: "item",
                column: "title")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "item_title_trgm_idx",
                table: "item");
        }
    }
}
