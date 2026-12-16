using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace KanbanBoard.Api.Data.Migrations
{
    /// <summary>
    /// 1.30.0: the board is split into products. Additive only: a Product table (ProveOut/CallOut, ReadOut),
    /// a ProductId column on WorkItem and Program whose default puts every existing card and program in
    /// ProveOut/CallOut, the product on BoardEvent, and a ReadOut program (part of ReadOut) so in-app reports
    /// from ReadOut land on its board.
    /// </summary>
    /// <remarks>
    /// WorkItem.ProductId has no database foreign key, on purpose: SQLite can only add one by rebuilding the
    /// whole WorkItem table (copy, drop, rename), which this migration must not do to the live board. The model
    /// keeps the relationship, and the app only ever stores products that exist (they are never deleted).
    /// </remarks>
    public partial class AddProducts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ProductId",
                table: "WorkItem",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "ProductId",
                table: "Program",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "Product",
                table: "BoardEvent",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Product",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    NormalizedName = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Product", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "Product",
                columns: new[] { "Id", "CreatedAt", "Name", "NormalizedName", "SortOrder" },
                values: new object[,]
                {
                    { 1, new DateTime(2026, 12, 16, 0, 0, 0, 0, DateTimeKind.Utc), "ProveOut/CallOut", "PROVEOUT/CALLOUT", 0 },
                    { 2, new DateTime(2026, 12, 16, 0, 0, 0, 0, DateTimeKind.Utc), "ReadOut", "READOUT", 1 }
                });

            migrationBuilder.UpdateData(
                table: "Program",
                keyColumn: "Id",
                keyValue: 1,
                column: "ProductId",
                value: 1);

            migrationBuilder.UpdateData(
                table: "Program",
                keyColumn: "Id",
                keyValue: 2,
                column: "ProductId",
                value: 1);

            migrationBuilder.CreateIndex(
                name: "IX_WorkItem_ProductId",
                table: "WorkItem",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_Product_NormalizedName",
                table: "Product",
                column: "NormalizedName",
                unique: true);

            // No AddForeignKey for WorkItem.ProductId: see the remarks above.

            // Events so far are all about ProveOut/CallOut cards.
            migrationBuilder.Sql("UPDATE BoardEvent SET Product = 'ProveOut/CallOut' WHERE Product IS NULL;");

            // The ReadOut program, part of ReadOut. Added by SQL rather than seed data: the board may already
            // have programs with any id, or even one named ReadOut (then that one moves to ReadOut).
            migrationBuilder.Sql(
                "INSERT INTO Program (Name, NormalizedName, SortOrder, CreatedAt, ProductId) " +
                "SELECT 'ReadOut', 'READOUT', COALESCE((SELECT MAX(SortOrder) FROM Program), -1) + 1, '2026-12-16 00:00:00', 2 " +
                "WHERE NOT EXISTS (SELECT 1 FROM Program WHERE NormalizedName = 'READOUT');");
            migrationBuilder.Sql("UPDATE Program SET ProductId = 2 WHERE NormalizedName = 'READOUT';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Product");

            migrationBuilder.DropIndex(
                name: "IX_WorkItem_ProductId",
                table: "WorkItem");

            migrationBuilder.DropColumn(
                name: "ProductId",
                table: "WorkItem");

            migrationBuilder.DropColumn(
                name: "ProductId",
                table: "Program");

            migrationBuilder.DropColumn(
                name: "Product",
                table: "BoardEvent");
        }
    }
}
