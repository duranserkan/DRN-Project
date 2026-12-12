using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sample.Infra.Databases.SampleIdentity.Migrations;

/// <inheritdoc />
public partial class _20261212074228_UpgradeIdentityV3 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "EmailIndex",
            schema: "sample_identity_context",
            table: "users");

        migrationBuilder.AlterColumn<string>(
            name: "phone_number",
            schema: "sample_identity_context",
            table: "users",
            type: "character varying(256)",
            maxLength: 256,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "text",
            oldNullable: true);

        migrationBuilder.AlterColumn<string>(
            name: "name",
            schema: "sample_identity_context",
            table: "user_tokens",
            type: "character varying(128)",
            maxLength: 128,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "text");

        migrationBuilder.AlterColumn<string>(
            name: "login_provider",
            schema: "sample_identity_context",
            table: "user_tokens",
            type: "character varying(128)",
            maxLength: 128,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "text");

        migrationBuilder.AlterColumn<string>(
            name: "provider_key",
            schema: "sample_identity_context",
            table: "user_logins",
            type: "character varying(128)",
            maxLength: 128,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "text");

        migrationBuilder.AlterColumn<string>(
            name: "login_provider",
            schema: "sample_identity_context",
            table: "user_logins",
            type: "character varying(128)",
            maxLength: 128,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "text");

        migrationBuilder.CreateTable(
            name: "user_passkeys",
            schema: "sample_identity_context",
            columns: table => new
            {
                credential_id = table.Column<byte[]>(type: "bytea", maxLength: 1024, nullable: false),
                user_id = table.Column<string>(type: "text", nullable: false),
                data = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_user_passkeys", x => x.credential_id);
                table.ForeignKey(
                    name: "fk_user_passkeys_users_user_id",
                    column: x => x.user_id,
                    principalSchema: "sample_identity_context",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "EmailIndex",
            schema: "sample_identity_context",
            table: "users",
            column: "normalized_email",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_user_passkeys_user_id",
            schema: "sample_identity_context",
            table: "user_passkeys",
            column: "user_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "user_passkeys",
            schema: "sample_identity_context");

        migrationBuilder.DropIndex(
            name: "EmailIndex",
            schema: "sample_identity_context",
            table: "users");

        migrationBuilder.AlterColumn<string>(
            name: "phone_number",
            schema: "sample_identity_context",
            table: "users",
            type: "text",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "character varying(256)",
            oldMaxLength: 256,
            oldNullable: true);

        migrationBuilder.AlterColumn<string>(
            name: "name",
            schema: "sample_identity_context",
            table: "user_tokens",
            type: "text",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(128)",
            oldMaxLength: 128);

        migrationBuilder.AlterColumn<string>(
            name: "login_provider",
            schema: "sample_identity_context",
            table: "user_tokens",
            type: "text",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(128)",
            oldMaxLength: 128);

        migrationBuilder.AlterColumn<string>(
            name: "provider_key",
            schema: "sample_identity_context",
            table: "user_logins",
            type: "text",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(128)",
            oldMaxLength: 128);

        migrationBuilder.AlterColumn<string>(
            name: "login_provider",
            schema: "sample_identity_context",
            table: "user_logins",
            type: "text",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(128)",
            oldMaxLength: 128);

        migrationBuilder.CreateIndex(
            name: "EmailIndex",
            schema: "sample_identity_context",
            table: "users",
            column: "normalized_email");
    }
}
