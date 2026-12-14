using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowForge.Migrations
{
    /// <inheritdoc />
    public partial class AddUsersAndWorkflowOwnership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Users",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Email = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    PasswordHash = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Role = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Users", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Users_Email",
                table: "Users",
                column: "Email",
                unique: true);

            migrationBuilder.AddColumn<int>(
                name: "UserId",
                table: "Workflows",
                type: "int",
                nullable: true);

            // Preserve existing workflows by assigning them to a locked legacy Admin account.
            // Use sp_executesql so SQL Server defers resolving the newly added UserId column within the same batch.
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [Workflows])
                BEGIN
                    DECLARE @LegacyAdminId INT;
                    INSERT INTO [Users] ([Email], [PasswordHash], [Role], [CreatedAt])
                    VALUES (N'legacy-admin@flowforge.local', N'!LOCKED_MIGRATED_ACCOUNT!', 1, SYSUTCDATETIME());
                    SET @LegacyAdminId = SCOPE_IDENTITY();

                    EXEC sp_executesql
                        N'UPDATE [Workflows] SET [UserId] = @OwnerId WHERE [UserId] IS NULL;',
                        N'@OwnerId INT',
                        @OwnerId = @LegacyAdminId;
                END
                """);

            migrationBuilder.AlterColumn<int>(
                name: "UserId",
                table: "Workflows",
                type: "int",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);

            migrationBuilder.DropColumn(
                name: "CreatedBy",
                table: "Workflows");

            migrationBuilder.CreateIndex(
                name: "IX_Workflows_UserId",
                table: "Workflows",
                column: "UserId");

            migrationBuilder.AddForeignKey(
                name: "FK_Workflows_Users_UserId",
                table: "Workflows",
                column: "UserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CreatedBy",
                table: "Workflows",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: false,
                defaultValue: "");

            migrationBuilder.Sql("""
                EXEC(N'
                    UPDATE w
                    SET w.[CreatedBy] = u.[Email]
                    FROM [Workflows] AS w
                    INNER JOIN [Users] AS u ON w.[UserId] = u.[Id];
                ');
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_Workflows_Users_UserId",
                table: "Workflows");

            migrationBuilder.DropIndex(
                name: "IX_Workflows_UserId",
                table: "Workflows");

            migrationBuilder.DropColumn(
                name: "UserId",
                table: "Workflows");

            migrationBuilder.DropTable(
                name: "Users");
        }
    }
}
