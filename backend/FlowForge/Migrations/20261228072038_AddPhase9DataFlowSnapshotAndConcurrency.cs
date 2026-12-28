using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FlowForge.Migrations
{
    /// <inheritdoc />
    public partial class AddPhase9DataFlowSnapshotAndConcurrency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FailureReason",
                table: "WorkflowExecutions",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StepsSnapshotJson",
                table: "WorkflowExecutions",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WorkflowNameSnapshot",
                table: "WorkflowExecutions",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OutputJson",
                table: "StepExecutionLogs",
                type: "nvarchar(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "StepActionType",
                table: "StepExecutionLogs",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "StepOrder",
                table: "StepExecutionLogs",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_WorkflowExecutions_WorkflowId_ActiveRunning",
                table: "WorkflowExecutions",
                column: "WorkflowId",
                unique: true,
                filter: "[Status] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WorkflowExecutions_WorkflowId_ActiveRunning",
                table: "WorkflowExecutions");

            migrationBuilder.DropColumn(
                name: "FailureReason",
                table: "WorkflowExecutions");

            migrationBuilder.DropColumn(
                name: "StepsSnapshotJson",
                table: "WorkflowExecutions");

            migrationBuilder.DropColumn(
                name: "WorkflowNameSnapshot",
                table: "WorkflowExecutions");

            migrationBuilder.DropColumn(
                name: "OutputJson",
                table: "StepExecutionLogs");

            migrationBuilder.DropColumn(
                name: "StepActionType",
                table: "StepExecutionLogs");

            migrationBuilder.DropColumn(
                name: "StepOrder",
                table: "StepExecutionLogs");
        }
    }
}
