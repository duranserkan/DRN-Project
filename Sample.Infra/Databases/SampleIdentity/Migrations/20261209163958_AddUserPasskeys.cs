using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sample.Infra.Databases.SampleIdentity.Migrations;

/// <inheritdoc />
public partial class _20261209163958_AddUserPasskeys : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            DECLARE
                oversized_phone_numbers bigint;
                oversized_token_names bigint;
                oversized_token_providers bigint;
                oversized_login_keys bigint;
                oversized_login_providers bigint;
            BEGIN
                SELECT COUNT(*) INTO oversized_phone_numbers
                FROM sample_identity_context.users
                WHERE char_length(phone_number) > 256;

                SELECT COUNT(*) INTO oversized_token_names
                FROM sample_identity_context.user_tokens
                WHERE char_length(name) > 128;

                SELECT COUNT(*) INTO oversized_token_providers
                FROM sample_identity_context.user_tokens
                WHERE char_length(login_provider) > 128;

                SELECT COUNT(*) INTO oversized_login_keys
                FROM sample_identity_context.user_logins
                WHERE char_length(provider_key) > 128;

                SELECT COUNT(*) INTO oversized_login_providers
                FROM sample_identity_context.user_logins
                WHERE char_length(login_provider) > 128;

                IF oversized_phone_numbers > 0
                    OR oversized_token_names > 0
                    OR oversized_token_providers > 0
                    OR oversized_login_keys > 0
                    OR oversized_login_providers > 0 THEN
                    RAISE EXCEPTION 'Identity v3 migration preflight failed for schema "sample_identity_context": oversized values exist (users.phone_number > 256: %, user_tokens.name > 128: %, user_tokens.login_provider > 128: %, user_logins.provider_key > 128: %, user_logins.login_provider > 128: %).',
                        oversized_phone_numbers,
                        oversized_token_names,
                        oversized_token_providers,
                        oversized_login_keys,
                        oversized_login_providers
                        USING ERRCODE = '22001',
                              HINT = 'Keep oversized columns as text in the EF model and regenerate the unapplied migration before retrying. Never truncate external login keys. See the EntityFramework README for upgrade steps.';
                END IF;
            END $$;
            """);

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
    }
}
