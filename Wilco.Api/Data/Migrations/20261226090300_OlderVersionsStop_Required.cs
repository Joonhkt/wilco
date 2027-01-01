using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wilco.Api.Data.Migrations
{
    /// <summary>
    ///     A version that does not know this one stops at its start instead of losing the protections of the database: each start calls the function of the
    ///     accounts, which gets another name; the former one only refuses. A backup made before has the former one back.
    /// </summary>
    public partial class OlderVersionsStop_Required : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Together or not at all: one command, in the transaction of the migration.
            migrationBuilder.Sql("""
                ALTER FUNCTION public.wilco_comptes_appliquer() RENAME TO wilco_accounts_apply;
                CREATE FUNCTION public.wilco_comptes_appliquer() RETURNS void LANGUAGE plpgsql AS $fn$
                BEGIN
                    RAISE EXCEPTION 'This database was updated by a newer wilco (1.0.0-beta.4 or later): an older version does not start on it. Nothing was changed. Start the newer version again, or restore the backup made before the update.';
                END;
                $fn$;
                REVOKE ALL ON FUNCTION public.wilco_comptes_appliquer() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP FUNCTION public.wilco_comptes_appliquer();
                ALTER FUNCTION public.wilco_accounts_apply() RENAME TO wilco_comptes_appliquer;
                """);
        }
    }
}
