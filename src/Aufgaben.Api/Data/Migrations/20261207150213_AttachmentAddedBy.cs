using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aufgaben.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AttachmentAddedBy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AddedById",
                table: "task_attachments",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_task_attachments_AddedById",
                table: "task_attachments",
                column: "AddedById");

            migrationBuilder.AddForeignKey(
                name: "FK_task_attachments_users_AddedById",
                table: "task_attachments",
                column: "AddedById",
                principalTable: "users",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // Anhänge aus der Zeit davor: Wer sie hochgeladen hat, steht im Verlauf (Eintrag "anhang" mit
            // demselben Dateinamen, im selben Augenblick angelegt). Anhänge aus E-Mails haben dort keinen
            // Eintrag, sie bleiben leer und zählen als mitgegeben.
            migrationBuilder.Sql("""
                UPDATE task_attachments a
                SET "AddedById" = (
                    SELECT e."ActorId"
                    FROM task_events e
                    WHERE e."TaskId" = a."TaskId" AND e."Kind" = 'anhang' AND e."Text" = a."FileName"
                      AND e."ActorId" IS NOT NULL
                      AND e."CreatedAt" >= a."CreatedAt" AND e."CreatedAt" < a."CreatedAt" + interval '1 minute'
                    ORDER BY e."CreatedAt", e."Id"
                    LIMIT 1);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_task_attachments_users_AddedById",
                table: "task_attachments");

            migrationBuilder.DropIndex(
                name: "IX_task_attachments_AddedById",
                table: "task_attachments");

            migrationBuilder.DropColumn(
                name: "AddedById",
                table: "task_attachments");
        }
    }
}
