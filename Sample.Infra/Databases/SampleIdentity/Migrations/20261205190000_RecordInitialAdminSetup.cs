using Microsoft.EntityFrameworkCore.Migrations;

namespace Sample.Infra.Databases.SampleIdentity.Migrations;

public partial class RecordInitialAdminSetup : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "initial_admin_setup",
            schema: "sample_identity_context",
            columns: table => new { completed = table.Column<bool>(type: "boolean", nullable: false) },
            constraints: table =>
            {
                table.PrimaryKey("pk_initial_admin_setup", row => row.completed);
                table.CheckConstraint("ck_initial_admin_setup_completed", "completed");
            });

        // The previous setup created this role even if its last member was later removed.
        migrationBuilder.Sql("""
            INSERT INTO sample_identity_context.initial_admin_setup (completed)
            SELECT TRUE WHERE EXISTS (
                SELECT 1 FROM sample_identity_context.roles WHERE normalized_name = 'SYSTEMADMIN'
            )
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "initial_admin_setup", schema: "sample_identity_context");
}
