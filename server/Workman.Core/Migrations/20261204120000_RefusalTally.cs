using Microsoft.EntityFrameworkCore.Migrations;
using Workman.Core.Data;

#nullable disable

namespace Workman.Core.Migrations
{
    /// <summary>
    /// ops-feedback/4 (doc 16 §4): <c>refusal_tally</c>, the counter beside a journalled <c>refused</c> event. The journal
    /// stays append-only (doc 02 §11); an identical refusal inside the window adds to its first event's tally instead of
    /// writing another event. A tenant table under the same policy as every other (doc 02 §15), listed in
    /// <see cref="TenantTables"/> through <see cref="Direct"/>. Raw SQL and outside the EF model, as
    /// <see cref="CalendarFeeds"/>: written and read by Dapper only.
    /// </summary>
    public partial class RefusalTally : Migration
    {
        /// <summary>The table's workspace column, for the policy; <see cref="TenantTables"/> lists it with TenantRls's.</summary>
        public static readonly IReadOnlyDictionary<string, string> Direct = new Dictionary<string, string>
        {
            ["refusal_tally"] = "workspace_id",
        };

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                $"""
                 CREATE TABLE refusal_tally (
                     event_seq    bigint PRIMARY KEY REFERENCES event (seq) ON DELETE CASCADE,
                     workspace_id uuid NOT NULL REFERENCES workspace (id) ON DELETE CASCADE,
                     count        integer NOT NULL DEFAULT 1 CHECK (count >= 1),
                     last_at      timestamptz NOT NULL DEFAULT now()
                 );
                 CREATE INDEX refusal_tally_workspace_idx ON refusal_tally (workspace_id);

                 GRANT SELECT, INSERT, UPDATE, DELETE ON refusal_tally TO {WorkmanConnections.AppRole};
                 """);

            foreach (var (table, column) in Direct)
            {
                var predicate = $"{column} = {TenantRls.Tenant}";
                migrationBuilder.Sql(
                    $"""
                     ALTER TABLE {table} ENABLE ROW LEVEL SECURITY;
                     ALTER TABLE {table} FORCE ROW LEVEL SECURITY;
                     CREATE POLICY {TenantRls.Policy} ON {table} USING ({predicate}) WITH CHECK ({predicate});
                     """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE refusal_tally;");
        }
    }
}
