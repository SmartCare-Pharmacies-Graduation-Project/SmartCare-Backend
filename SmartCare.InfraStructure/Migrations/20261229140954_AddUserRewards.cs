using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartCare.InfraStructure.Migrations
{
    /// <inheritdoc />
    public partial class AddUserRewards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Delivery_AspNetUsers_Id",
                table: "Delivery");

            migrationBuilder.DropForeignKey(
                name: "FK_OnlineOrders_Delivery_DeliveryId",
                table: "OnlineOrders");

            migrationBuilder.DropPrimaryKey(
                name: "PK_Delivery",
                table: "Delivery");

            migrationBuilder.RenameTable(
                name: "Delivery",
                newName: "Deliveries");

            migrationBuilder.AddColumn<Guid>(
                name: "CheckoutId",
                table: "Order",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "CashInHand",
                table: "Deliveries",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "CashLimit",
                table: "Deliveries",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 3000m);

            migrationBuilder.AddColumn<bool>(
                name: "IsSuspended",
                table: "Deliveries",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastAssignedAt",
                table: "Deliveries",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "LastLatitude",
                table: "Deliveries",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastLocationAt",
                table: "Deliveries",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "LastLongitude",
                table: "Deliveries",
                type: "float",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxActiveOrders",
                table: "Deliveries",
                type: "int",
                nullable: false,
                defaultValue: 2);

            migrationBuilder.AddColumn<int>(
                name: "ShiftStatus",
                table: "Deliveries",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "SuspensionReason",
                table: "Deliveries",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VehiclePlate",
                table: "Deliveries",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "VehicleType",
                table: "Deliveries",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddPrimaryKey(
                name: "PK_Deliveries",
                table: "Deliveries",
                column: "Id");

            migrationBuilder.CreateTable(
                name: "CashEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DriverId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    AssignmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Type = table.Column<int>(type: "int", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    RecordedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CashEntries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DeliveryAssignments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DriverId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    DistanceKm = table.Column<decimal>(type: "decimal(9,2)", nullable: false),
                    DriverEarning = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    CashToCollect = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    OfferedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    OfferExpiresAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    AcceptedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ArrivedAtStoreAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    PickedUpAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ArrivedAtCustomerAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    ClosedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CodeAttempts = table.Column<int>(type: "int", nullable: false),
                    FailureReason = table.Column<int>(type: "int", nullable: true),
                    Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeliveryAssignments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DeliveryAssignments_Deliveries_DriverId",
                        column: x => x.DriverId,
                        principalTable: "Deliveries",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_DeliveryAssignments_OnlineOrders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "OnlineOrders",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "DriverLocationPings",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    DriverId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    Latitude = table.Column<double>(type: "float", nullable: false),
                    Longitude = table.Column<double>(type: "float", nullable: false),
                    RecordedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DriverLocationPings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DriverShifts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DriverId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    EndedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DriverShifts", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Order_CheckoutId",
                table: "Order",
                column: "CheckoutId");

            migrationBuilder.CreateIndex(
                name: "IX_CashEntries_DriverId_CreatedAt",
                table: "CashEntries",
                columns: new[] { "DriverId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryAssignments_DriverId_Status",
                table: "DeliveryAssignments",
                columns: new[] { "DriverId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_DeliveryAssignments_OrderId",
                table: "DeliveryAssignments",
                column: "OrderId",
                unique: true,
                filter: "[Status] <= 4");

            migrationBuilder.CreateIndex(
                name: "IX_DriverLocationPings_DriverId_RecordedAt",
                table: "DriverLocationPings",
                columns: new[] { "DriverId", "RecordedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_DriverShifts_DriverId",
                table: "DriverShifts",
                column: "DriverId",
                unique: true,
                filter: "[EndedAt] IS NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_Deliveries_AspNetUsers_Id",
                table: "Deliveries",
                column: "Id",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_OnlineOrders_Deliveries_DeliveryId",
                table: "OnlineOrders",
                column: "DeliveryId",
                principalTable: "Deliveries",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Deliveries_AspNetUsers_Id",
                table: "Deliveries");

            migrationBuilder.DropForeignKey(
                name: "FK_OnlineOrders_Deliveries_DeliveryId",
                table: "OnlineOrders");

            migrationBuilder.DropTable(
                name: "CashEntries");

            migrationBuilder.DropTable(
                name: "DeliveryAssignments");

            migrationBuilder.DropTable(
                name: "DriverLocationPings");

            migrationBuilder.DropTable(
                name: "DriverShifts");

            migrationBuilder.DropIndex(
                name: "IX_Order_CheckoutId",
                table: "Order");

            migrationBuilder.DropPrimaryKey(
                name: "PK_Deliveries",
                table: "Deliveries");

            migrationBuilder.DropColumn(
                name: "CheckoutId",
                table: "Order");

            migrationBuilder.DropColumn(
                name: "CashInHand",
                table: "Deliveries");

            migrationBuilder.DropColumn(
                name: "CashLimit",
                table: "Deliveries");

            migrationBuilder.DropColumn(
                name: "IsSuspended",
                table: "Deliveries");

            migrationBuilder.DropColumn(
                name: "LastAssignedAt",
                table: "Deliveries");

            migrationBuilder.DropColumn(
                name: "LastLatitude",
                table: "Deliveries");

            migrationBuilder.DropColumn(
                name: "LastLocationAt",
                table: "Deliveries");

            migrationBuilder.DropColumn(
                name: "LastLongitude",
                table: "Deliveries");

            migrationBuilder.DropColumn(
                name: "MaxActiveOrders",
                table: "Deliveries");

            migrationBuilder.DropColumn(
                name: "ShiftStatus",
                table: "Deliveries");

            migrationBuilder.DropColumn(
                name: "SuspensionReason",
                table: "Deliveries");

            migrationBuilder.DropColumn(
                name: "VehiclePlate",
                table: "Deliveries");

            migrationBuilder.DropColumn(
                name: "VehicleType",
                table: "Deliveries");

            migrationBuilder.RenameTable(
                name: "Deliveries",
                newName: "Delivery");

            migrationBuilder.AddPrimaryKey(
                name: "PK_Delivery",
                table: "Delivery",
                column: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_Delivery_AspNetUsers_Id",
                table: "Delivery",
                column: "Id",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_OnlineOrders_Delivery_DeliveryId",
                table: "OnlineOrders",
                column: "DeliveryId",
                principalTable: "Delivery",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
