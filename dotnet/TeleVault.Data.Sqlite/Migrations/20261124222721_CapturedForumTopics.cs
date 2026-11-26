using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261124222721_CapturedForumTopics : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "TopicId",
            table: "SearchDocument",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "TelegramForum",
            table: "Peer",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "TopicId",
            table: "MessageObservationRow",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "TopicId",
            table: "CurrentConversation",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "ArchivedForumTopic",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                Id = table.Column<long>(type: "INTEGER", nullable: false),
                PeerId = table.Column<long>(type: "INTEGER", nullable: false),
                Topic = table.Column<int>(type: "INTEGER", nullable: false),
                BatchId = table.Column<long>(type: "INTEGER", nullable: false),
                Title = table.Column<string>(type: "TEXT", nullable: true),
                IconColor = table.Column<int>(type: "INTEGER", nullable: true),
                Emoji = table.Column<long>(type: "INTEGER", nullable: true),
                Closed = table.Column<bool>(type: "INTEGER", nullable: true),
                Pinned = table.Column<bool>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ArchivedForumTopic", x => new { x.WorkspaceId, x.AccountId, x.Id });
                table.ForeignKey(
                    name: "FK_ArchivedForumTopic_CaptureBatch_WorkspaceId_AccountId_BatchId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.BatchId },
                    principalTable: "CaptureBatch",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ArchivedForumTopic_Peer_WorkspaceId_AccountId_PeerId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.PeerId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ArchivedForumTopic_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_CurrentConversation_WorkspaceId_AccountId_PeerId_TopicId_SourceId",
            table: "CurrentConversation",
            columns: new[] { "WorkspaceId", "AccountId", "PeerId", "TopicId", "SourceId" });

        migrationBuilder.CreateIndex(
            name: "IX_ArchivedForumTopic_WorkspaceId_AccountId_BatchId",
            table: "ArchivedForumTopic",
            columns: new[] { "WorkspaceId", "AccountId", "BatchId" });

        migrationBuilder.CreateIndex(
            name: "IX_ArchivedForumTopic_WorkspaceId_AccountId_PeerId_Topic_Id",
            table: "ArchivedForumTopic",
            columns: new[] { "WorkspaceId", "AccountId", "PeerId", "Topic", "Id" });
        migrationBuilder.Sql("PRAGMA user_version = 11");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ArchivedForumTopic");

        migrationBuilder.DropIndex(
            name: "IX_CurrentConversation_WorkspaceId_AccountId_PeerId_TopicId_SourceId",
            table: "CurrentConversation");

        migrationBuilder.DropColumn(
            name: "TopicId",
            table: "SearchDocument");

        migrationBuilder.DropColumn(
            name: "TelegramForum",
            table: "Peer");

        migrationBuilder.DropColumn(
            name: "TopicId",
            table: "MessageObservationRow");

        migrationBuilder.DropColumn(
            name: "TopicId",
            table: "CurrentConversation");
        migrationBuilder.Sql("PRAGMA user_version = 10");
    }
}
