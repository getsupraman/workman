using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Workman.Core.Migrations
{
    /// <summary>
    /// ops-feedback/7 (doc 16 §7): waiting as state. <c>follow_up</c> is the chase date of a blocked item, stored as
    /// <see cref="ItemDates"/> stores <c>due</c> — a calendar day (<c>follow_up_on</c>) or an instant
    /// (<c>follow_up_at</c>), never both — and read in the workspace's zone by <c>item_follow_up_end</c>. Only a blocked
    /// item carries one: leaving <c>blocked</c> clears it, and the schema refuses a chase date on any other status. A
    /// <c>wait</c> may now sit directly under a project. Raw SQL and outside the EF model, as <see cref="ItemDates"/>.
    /// </summary>
    public partial class FollowUp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                ALTER TABLE item
                    ADD COLUMN follow_up_on date NULL,
                    ADD COLUMN follow_up_at timestamptz NULL,
                    ADD CONSTRAINT item_follow_up_one_form CHECK (follow_up_on IS NULL OR follow_up_at IS NULL),
                    ADD CONSTRAINT item_follow_up_only_blocked
                        CHECK (status = 'blocked' OR (follow_up_on IS NULL AND follow_up_at IS NULL));

                CREATE INDEX item_follow_up_idx ON item (workspace_id, follow_up_on, follow_up_at)
                    WHERE follow_up_on IS NOT NULL OR follow_up_at IS NOT NULL;

                CREATE FUNCTION item_follow_up_end(i item) RETURNS timestamptz
                LANGUAGE sql STABLE AS $fn$
                    SELECT date_value_end(i.follow_up_on, i.follow_up_at, timezone_of(i.workspace_id))
                $fn$;

                UPDATE item_kind SET allowed_parent_kinds = array_append(allowed_parent_kinds, 'project')
                 WHERE key = 'wait' AND NOT ('project' = ANY (allowed_parent_kinds));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                UPDATE item_kind SET allowed_parent_kinds = array_remove(allowed_parent_kinds, 'project')
                 WHERE key = 'wait';

                DROP FUNCTION item_follow_up_end(item);
                DROP INDEX item_follow_up_idx;
                ALTER TABLE item
                    DROP CONSTRAINT item_follow_up_only_blocked,
                    DROP CONSTRAINT item_follow_up_one_form,
                    DROP COLUMN follow_up_at,
                    DROP COLUMN follow_up_on;
                """);
        }
    }
}
