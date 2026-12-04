using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Workman.Core.Migrations
{
    /// <summary>
    /// ops-feedback/3 (doc 16 §3): every verification says what it observed. <c>basis</c> is <c>planned</c> (the item's own
    /// <c>verify_cmd</c>, run), <c>substitute</c> (another command run instead, with the <c>reason</c>), <c>confirmed</c> (a
    /// person's word, the <see cref="HumanConfirmation"/> row) or <c>inherited</c> (another item's passed verification,
    /// <c>inherited_from</c>, with the <c>reason</c>). Backfill: a row with <c>confirmed_by</c> is <c>confirmed</c>, every
    /// other row <c>planned</c>. Raw SQL and outside the EF model, as <see cref="HumanConfirmation"/>.
    /// </summary>
    public partial class TypedEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                ALTER TABLE verification
                    ADD COLUMN basis          text NOT NULL DEFAULT 'planned',
                    ADD COLUMN reason         text NULL,
                    ADD COLUMN inherited_from uuid NULL REFERENCES item (id);

                UPDATE verification SET basis = 'confirmed' WHERE confirmed_by IS NOT NULL;

                ALTER TABLE verification
                    ADD CONSTRAINT verification_basis_known
                        CHECK (basis IN ('planned', 'substitute', 'confirmed', 'inherited')),
                    ADD CONSTRAINT verification_basis_confirmed
                        CHECK ((basis = 'confirmed') = (confirmed_by IS NOT NULL)),
                    ADD CONSTRAINT verification_substitute_whole
                        CHECK (basis <> 'substitute' OR (command IS NOT NULL AND reason IS NOT NULL)),
                    ADD CONSTRAINT verification_inherited_whole
                        CHECK ((basis = 'inherited') = (inherited_from IS NOT NULL)
                               AND (basis <> 'inherited' OR reason IS NOT NULL)),
                    ADD CONSTRAINT verification_reason_deviation
                        CHECK (reason IS NULL OR basis IN ('substitute', 'inherited'));

                CREATE INDEX verification_inherited_from_idx ON verification (inherited_from)
                    WHERE inherited_from IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP INDEX verification_inherited_from_idx;

                ALTER TABLE verification
                    DROP CONSTRAINT verification_reason_deviation,
                    DROP CONSTRAINT verification_inherited_whole,
                    DROP CONSTRAINT verification_substitute_whole,
                    DROP CONSTRAINT verification_basis_confirmed,
                    DROP CONSTRAINT verification_basis_known,
                    DROP COLUMN inherited_from,
                    DROP COLUMN reason,
                    DROP COLUMN basis;
                """);
        }
    }
}
