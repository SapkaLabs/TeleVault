using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeleVault.Data.Sqlite.Migrations;

/// <inheritdoc />
public partial class _20261122190209_InitialArchive : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ApplicationUser",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ApplicationUser", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "ArchiveStore",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false),
                Identity = table.Column<string>(type: "TEXT", nullable: false),
                MediaInitialized = table.Column<bool>(type: "INTEGER", nullable: false),
                LastId = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ArchiveStore", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Workspace",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Workspace", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "BrowserStream",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                Epoch = table.Column<Guid>(type: "TEXT", nullable: false),
                Floor = table.Column<long>(type: "INTEGER", nullable: false),
                HighWater = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BrowserStream", x => x.WorkspaceId);
                table.ForeignKey(
                    name: "FK_BrowserStream_Workspace_WorkspaceId",
                    column: x => x.WorkspaceId,
                    principalTable: "Workspace",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "TelegramAccount",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                Name = table.Column<string>(type: "TEXT", nullable: false),
                SortName = table.Column<string>(type: "TEXT", nullable: false),
                TelegramUserId = table.Column<long>(type: "INTEGER", nullable: true),
                ActiveTelegramUserId = table.Column<long>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TelegramAccount", x => new { x.WorkspaceId, x.AccountId });
                table.ForeignKey(
                    name: "FK_TelegramAccount_Workspace_WorkspaceId",
                    column: x => x.WorkspaceId,
                    principalTable: "Workspace",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "TelegramRegistration",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                Revision = table.Column<Guid>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TelegramRegistration", x => x.WorkspaceId);
                table.ForeignKey(
                    name: "FK_TelegramRegistration_Workspace_WorkspaceId",
                    column: x => x.WorkspaceId,
                    principalTable: "Workspace",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "WorkspaceMembership",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                UserId = table.Column<long>(type: "INTEGER", nullable: false),
                Role = table.Column<int>(type: "INTEGER", nullable: false),
                Active = table.Column<bool>(type: "INTEGER", nullable: false),
                Revision = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WorkspaceMembership", x => new { x.WorkspaceId, x.UserId });
                table.ForeignKey(
                    name: "FK_WorkspaceMembership_ApplicationUser_UserId",
                    column: x => x.UserId,
                    principalTable: "ApplicationUser",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_WorkspaceMembership_Workspace_WorkspaceId",
                    column: x => x.WorkspaceId,
                    principalTable: "Workspace",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "AccountControl",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                Generation = table.Column<long>(type: "INTEGER", nullable: false),
                Revision = table.Column<long>(type: "INTEGER", nullable: false),
                PolicyRevision = table.Column<long>(type: "INTEGER", nullable: false),
                SourceEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                Paused = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AccountControl", x => new { x.WorkspaceId, x.AccountId });
                table.ForeignKey(
                    name: "FK_AccountControl_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "Blob",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                Id = table.Column<long>(type: "INTEGER", nullable: false),
                StorageKey = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Blob", x => new { x.WorkspaceId, x.AccountId, x.Id });
                table.ForeignKey(
                    name: "FK_Blob_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "BrowserNotification",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                Id = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: true),
                Resource = table.Column<int>(type: "INTEGER", nullable: false),
                CommittedAt = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BrowserNotification", x => new { x.WorkspaceId, x.Id });
                table.ForeignKey(
                    name: "FK_BrowserNotification_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_BrowserNotification_Workspace_WorkspaceId",
                    column: x => x.WorkspaceId,
                    principalTable: "Workspace",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "CaptureBatch",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                Id = table.Column<long>(type: "INTEGER", nullable: false),
                Delivery = table.Column<Guid>(type: "TEXT", nullable: false),
                Receipt = table.Column<long>(type: "INTEGER", nullable: true),
                Generation = table.Column<long>(type: "INTEGER", nullable: false),
                PolicyRevision = table.Column<long>(type: "INTEGER", nullable: false),
                ControlRevision = table.Column<long>(type: "INTEGER", nullable: false),
                Origin = table.Column<int>(type: "INTEGER", nullable: false),
                ObservedAt = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CaptureBatch", x => new { x.WorkspaceId, x.AccountId, x.Id });
                table.ForeignKey(
                    name: "FK_CaptureBatch_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "CapturePolicy",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                Desired = table.Column<long>(type: "INTEGER", nullable: false),
                Applied = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CapturePolicy", x => new { x.WorkspaceId, x.AccountId });
                table.ForeignKey(
                    name: "FK_CapturePolicy_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "CapturePolicyRevision",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                Revision = table.Column<long>(type: "INTEGER", nullable: false),
                At = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CapturePolicyRevision", x => new { x.WorkspaceId, x.AccountId, x.Revision });
                table.ForeignKey(
                    name: "FK_CapturePolicyRevision_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "Peer",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                Id = table.Column<long>(type: "INTEGER", nullable: false),
                SearchId = table.Column<long>(type: "INTEGER", nullable: false),
                Kind = table.Column<int>(type: "INTEGER", nullable: false),
                SourceId = table.Column<long>(type: "INTEGER", nullable: false),
                Name = table.Column<string>(type: "TEXT", nullable: false),
                SortName = table.Column<string>(type: "TEXT", nullable: false),
                Selected = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Peer", x => new { x.WorkspaceId, x.AccountId, x.Id });
                table.ForeignKey(
                    name: "FK_Peer_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "SourceCheckpoint",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                Receipt = table.Column<long>(type: "INTEGER", nullable: false),
                Position = table.Column<byte[]>(type: "BLOB", nullable: false),
                ProtectedPeers = table.Column<byte[]>(type: "BLOB", nullable: false),
                Connection = table.Column<int>(type: "INTEGER", nullable: false),
                Generation = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SourceCheckpoint", x => new { x.WorkspaceId, x.AccountId });
                table.ForeignKey(
                    name: "FK_SourceCheckpoint_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "TelegramSession",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                Generation = table.Column<long>(type: "INTEGER", nullable: false),
                AttemptId = table.Column<Guid>(type: "TEXT", nullable: true),
                Registration = table.Column<Guid>(type: "TEXT", nullable: true),
                Revision = table.Column<long>(type: "INTEGER", nullable: false),
                WasPaused = table.Column<bool>(type: "INTEGER", nullable: false),
                UnconfirmedLogin = table.Column<bool>(type: "INTEGER", nullable: false),
                Phase = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TelegramSession", x => new { x.WorkspaceId, x.AccountId });
                table.ForeignKey(
                    name: "FK_TelegramSession_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "SecurityAuditEvent",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                Id = table.Column<long>(type: "INTEGER", nullable: false),
                ActorId = table.Column<long>(type: "INTEGER", nullable: true),
                AccountId = table.Column<long>(type: "INTEGER", nullable: true),
                Action = table.Column<string>(type: "TEXT", nullable: false),
                Revision = table.Column<long>(type: "INTEGER", nullable: false),
                At = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SecurityAuditEvent", x => new { x.WorkspaceId, x.Id });
                table.ForeignKey(
                    name: "FK_SecurityAuditEvent_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SecurityAuditEvent_WorkspaceMembership_WorkspaceId_ActorId",
                    columns: x => new { x.WorkspaceId, x.ActorId },
                    principalTable: "WorkspaceMembership",
                    principalColumns: new[] { "WorkspaceId", "UserId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SecurityAuditEvent_Workspace_WorkspaceId",
                    column: x => x.WorkspaceId,
                    principalTable: "Workspace",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "TelegramAccountGrant",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                UserId = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_TelegramAccountGrant", x => new { x.WorkspaceId, x.AccountId, x.UserId });
                table.ForeignKey(
                    name: "FK_TelegramAccountGrant_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_TelegramAccountGrant_WorkspaceMembership_WorkspaceId_UserId",
                    columns: x => new { x.WorkspaceId, x.UserId },
                    principalTable: "WorkspaceMembership",
                    principalColumns: new[] { "WorkspaceId", "UserId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "VerifiedChunk",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                BlobId = table.Column<long>(type: "INTEGER", nullable: false),
                Offset = table.Column<long>(type: "INTEGER", nullable: false),
                Length = table.Column<int>(type: "INTEGER", nullable: false),
                Digest = table.Column<byte[]>(type: "BLOB", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_VerifiedChunk", x => new { x.WorkspaceId, x.AccountId, x.BlobId, x.Offset });
                table.ForeignKey(
                    name: "FK_VerifiedChunk_Blob_WorkspaceId_AccountId_BlobId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.BlobId },
                    principalTable: "Blob",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_VerifiedChunk_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "CoverageInterval",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                Id = table.Column<long>(type: "INTEGER", nullable: false),
                BatchId = table.Column<long>(type: "INTEGER", nullable: true),
                At = table.Column<long>(type: "INTEGER", nullable: false),
                Reason = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CoverageInterval", x => new { x.WorkspaceId, x.AccountId, x.Id });
                table.ForeignKey(
                    name: "FK_CoverageInterval_CaptureBatch_WorkspaceId_AccountId_BatchId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.BatchId },
                    principalTable: "CaptureBatch",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CoverageInterval_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "CaptureSelection",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                Revision = table.Column<long>(type: "INTEGER", nullable: false),
                PeerId = table.Column<long>(type: "INTEGER", nullable: false),
                Selected = table.Column<bool>(type: "INTEGER", nullable: false),
                InheritedFrom = table.Column<long>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CaptureSelection", x => new { x.WorkspaceId, x.AccountId, x.Revision, x.PeerId });
                table.ForeignKey(
                    name: "FK_CaptureSelection_CapturePolicyRevision_WorkspaceId_AccountId_Revision",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.Revision },
                    principalTable: "CapturePolicyRevision",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Revision" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CaptureSelection_Peer_WorkspaceId_AccountId_InheritedFrom",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.InheritedFrom },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CaptureSelection_Peer_WorkspaceId_AccountId_PeerId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.PeerId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CaptureSelection_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ChatMigration",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                PredecessorId = table.Column<long>(type: "INTEGER", nullable: false),
                SuccessorId = table.Column<long>(type: "INTEGER", nullable: true),
                State = table.Column<int>(type: "INTEGER", nullable: false),
                ObservedAt = table.Column<long>(type: "INTEGER", nullable: false),
                Evidence = table.Column<byte[]>(type: "BLOB", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ChatMigration", x => new { x.WorkspaceId, x.AccountId, x.PredecessorId });
                table.ForeignKey(
                    name: "FK_ChatMigration_Peer_WorkspaceId_AccountId_PredecessorId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.PredecessorId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ChatMigration_Peer_WorkspaceId_AccountId_SuccessorId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.SuccessorId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ChatMigration_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "Message",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                Id = table.Column<long>(type: "INTEGER", nullable: false),
                PeerId = table.Column<long>(type: "INTEGER", nullable: false),
                SourceId = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Message", x => new { x.WorkspaceId, x.AccountId, x.Id });
                table.ForeignKey(
                    name: "FK_Message_Peer_WorkspaceId_AccountId_PeerId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.PeerId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Message_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ReaderSettings",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                UserId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: true),
                PeerId = table.Column<long>(type: "INTEGER", nullable: true),
                Theme = table.Column<int>(type: "INTEGER", nullable: false),
                Revision = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ReaderSettings", x => new { x.WorkspaceId, x.UserId });
                table.ForeignKey(
                    name: "FK_ReaderSettings_Peer_WorkspaceId_AccountId_PeerId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.PeerId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ReaderSettings_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ReaderSettings_WorkspaceMembership_WorkspaceId_UserId",
                    columns: x => new { x.WorkspaceId, x.UserId },
                    principalTable: "WorkspaceMembership",
                    principalColumns: new[] { "WorkspaceId", "UserId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ReaderSettings_Workspace_WorkspaceId",
                    column: x => x.WorkspaceId,
                    principalTable: "Workspace",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ArchiveJob",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                Id = table.Column<long>(type: "INTEGER", nullable: false),
                Kind = table.Column<int>(type: "INTEGER", nullable: false),
                Target = table.Column<string>(type: "TEXT", nullable: false),
                PeerId = table.Column<long>(type: "INTEGER", nullable: false),
                MediaId = table.Column<long>(type: "INTEGER", nullable: true),
                Status = table.Column<int>(type: "INTEGER", nullable: false),
                Condition = table.Column<int>(type: "INTEGER", nullable: true),
                Progress = table.Column<long>(type: "INTEGER", nullable: false),
                Failures = table.Column<int>(type: "INTEGER", nullable: false),
                EligibleAt = table.Column<long>(type: "INTEGER", nullable: false),
                Episode = table.Column<int>(type: "INTEGER", nullable: false),
                AttemptId = table.Column<long>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ArchiveJob", x => new { x.WorkspaceId, x.AccountId, x.Id });
                table.ForeignKey(
                    name: "FK_ArchiveJob_Peer_WorkspaceId_AccountId_PeerId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.PeerId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ArchiveJob_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ArchiveJob_MediaRevision_WorkspaceId_AccountId_MediaId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.MediaId },
                    principalTable: "MediaRevision",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "BackfillCursor",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                JobId = table.Column<long>(type: "INTEGER", nullable: false),
                NextBefore = table.Column<int>(type: "INTEGER", nullable: false),
                UpperBound = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BackfillCursor", x => new { x.WorkspaceId, x.AccountId, x.JobId });
                table.ForeignKey(
                    name: "FK_BackfillCursor_ArchiveJob_WorkspaceId_AccountId_JobId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.JobId },
                    principalTable: "ArchiveJob",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_BackfillCursor_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "JobAttempt",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                JobId = table.Column<long>(type: "INTEGER", nullable: false),
                Id = table.Column<long>(type: "INTEGER", nullable: false),
                Owner = table.Column<Guid>(type: "TEXT", nullable: false),
                Generation = table.Column<long>(type: "INTEGER", nullable: false),
                PolicyRevision = table.Column<long>(type: "INTEGER", nullable: false),
                ControlRevision = table.Column<long>(type: "INTEGER", nullable: false),
                Episode = table.Column<int>(type: "INTEGER", nullable: false),
                ExpiresAt = table.Column<long>(type: "INTEGER", nullable: false),
                Result = table.Column<int>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_JobAttempt", x => new { x.WorkspaceId, x.AccountId, x.JobId, x.Id });
                table.ForeignKey(
                    name: "FK_JobAttempt_ArchiveJob_WorkspaceId_AccountId_JobId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.JobId },
                    principalTable: "ArchiveJob",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_JobAttempt_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "CaptureInputRow",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                BatchId = table.Column<long>(type: "INTEGER", nullable: false),
                Ordinal = table.Column<int>(type: "INTEGER", nullable: false),
                Outcome = table.Column<int>(type: "INTEGER", nullable: false),
                PeerKind = table.Column<int>(type: "INTEGER", nullable: true),
                SourcePeerId = table.Column<long>(type: "INTEGER", nullable: true),
                SourceMessageId = table.Column<long>(type: "INTEGER", nullable: true),
                RepeatedObservationId = table.Column<long>(type: "INTEGER", nullable: true),
                ProtectedEvidence = table.Column<byte[]>(type: "BLOB", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CaptureInputRow", x => new { x.WorkspaceId, x.AccountId, x.BatchId, x.Ordinal });
                table.ForeignKey(
                    name: "FK_CaptureInputRow_CaptureBatch_WorkspaceId_AccountId_BatchId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.BatchId },
                    principalTable: "CaptureBatch",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CaptureInputRow_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CaptureInputRow_MessageObservationRow_WorkspaceId_AccountId_RepeatedObservationId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.RepeatedObservationId },
                    principalTable: "MessageObservationRow",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "MessageObservationRow",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                Id = table.Column<long>(type: "INTEGER", nullable: false),
                MessageId = table.Column<long>(type: "INTEGER", nullable: false),
                BatchId = table.Column<long>(type: "INTEGER", nullable: false),
                Ordinal = table.Column<int>(type: "INTEGER", nullable: false),
                Disposition = table.Column<int>(type: "INTEGER", nullable: false),
                StreamKind = table.Column<int>(type: "INTEGER", nullable: true),
                StreamId = table.Column<long>(type: "INTEGER", nullable: true),
                Pts = table.Column<int>(type: "INTEGER", nullable: true),
                SourceIdentity = table.Column<byte[]>(type: "BLOB", nullable: false),
                Deleted = table.Column<bool>(type: "INTEGER", nullable: false),
                Body = table.Column<string>(type: "TEXT", nullable: true),
                SentAt = table.Column<long>(type: "INTEGER", nullable: true),
                EditedAt = table.Column<long>(type: "INTEGER", nullable: true),
                SenderKind = table.Column<int>(type: "INTEGER", nullable: true),
                SenderId = table.Column<long>(type: "INTEGER", nullable: true),
                SenderDisplay = table.Column<string>(type: "TEXT", nullable: true),
                Outgoing = table.Column<bool>(type: "INTEGER", nullable: true),
                ReplyTo = table.Column<long>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MessageObservationRow", x => new { x.WorkspaceId, x.AccountId, x.Id });
                table.ForeignKey(
                    name: "FK_MessageObservationRow_CaptureBatch_WorkspaceId_AccountId_BatchId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.BatchId },
                    principalTable: "CaptureBatch",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_MessageObservationRow_CaptureInputRow_WorkspaceId_AccountId_BatchId_Ordinal",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.BatchId, x.Ordinal },
                    principalTable: "CaptureInputRow",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "BatchId", "Ordinal" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_MessageObservationRow_Message_WorkspaceId_AccountId_MessageId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.MessageId },
                    principalTable: "Message",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_MessageObservationRow_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "CurrentConversation",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                MessageId = table.Column<long>(type: "INTEGER", nullable: false),
                PeerId = table.Column<long>(type: "INTEGER", nullable: false),
                SourceId = table.Column<long>(type: "INTEGER", nullable: false),
                ObservationId = table.Column<long>(type: "INTEGER", nullable: false),
                SentAt = table.Column<long>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CurrentConversation", x => new { x.WorkspaceId, x.AccountId, x.MessageId });
                table.ForeignKey(
                    name: "FK_CurrentConversation_MessageObservationRow_WorkspaceId_AccountId_ObservationId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.ObservationId },
                    principalTable: "MessageObservationRow",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CurrentConversation_Message_WorkspaceId_AccountId_MessageId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.MessageId },
                    principalTable: "Message",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CurrentConversation_Peer_WorkspaceId_AccountId_PeerId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.PeerId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CurrentConversation_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "MediaRevision",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                Id = table.Column<long>(type: "INTEGER", nullable: false),
                ObservationId = table.Column<long>(type: "INTEGER", nullable: false),
                Position = table.Column<int>(type: "INTEGER", nullable: false),
                Kind = table.Column<int>(type: "INTEGER", nullable: false),
                SourceId = table.Column<long>(type: "INTEGER", nullable: true),
                Mime = table.Column<string>(type: "TEXT", nullable: true),
                FileName = table.Column<string>(type: "TEXT", nullable: true),
                Length = table.Column<long>(type: "INTEGER", nullable: true),
                ProtectedLocator = table.Column<byte[]>(type: "BLOB", nullable: true),
                ProtectedMetadata = table.Column<byte[]>(type: "BLOB", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MediaRevision", x => new { x.WorkspaceId, x.AccountId, x.Id });
                table.ForeignKey(
                    name: "FK_MediaRevision_MessageObservationRow_WorkspaceId_AccountId_ObservationId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.ObservationId },
                    principalTable: "MessageObservationRow",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_MediaRevision_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ObservationResolution",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                ObservationId = table.Column<long>(type: "INTEGER", nullable: false),
                Id = table.Column<long>(type: "INTEGER", nullable: false),
                Disposition = table.Column<int>(type: "INTEGER", nullable: false),
                Evidence = table.Column<byte[]>(type: "BLOB", nullable: false),
                At = table.Column<long>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ObservationResolution", x => new { x.WorkspaceId, x.AccountId, x.ObservationId, x.Id });
                table.ForeignKey(
                    name: "FK_ObservationResolution_MessageObservationRow_WorkspaceId_AccountId_ObservationId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.ObservationId },
                    principalTable: "MessageObservationRow",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ObservationResolution_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "SearchDocument",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false),
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                PeerId = table.Column<long>(type: "INTEGER", nullable: false),
                MessageId = table.Column<long>(type: "INTEGER", nullable: false),
                SourceId = table.Column<long>(type: "INTEGER", nullable: false),
                ObservationId = table.Column<long>(type: "INTEGER", nullable: false),
                Body = table.Column<string>(type: "TEXT", nullable: false),
                Deleted = table.Column<bool>(type: "INTEGER", nullable: false),
                SentAt = table.Column<long>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SearchDocument", x => x.Id);
                table.ForeignKey(
                    name: "FK_SearchDocument_MessageObservationRow_WorkspaceId_AccountId_ObservationId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.ObservationId },
                    principalTable: "MessageObservationRow",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SearchDocument_Message_WorkspaceId_AccountId_MessageId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.MessageId },
                    principalTable: "Message",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SearchDocument_Peer_WorkspaceId_AccountId_PeerId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.PeerId },
                    principalTable: "Peer",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_SearchDocument_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "MediaAcquisition",
            columns: table => new
            {
                WorkspaceId = table.Column<long>(type: "INTEGER", nullable: false),
                AccountId = table.Column<long>(type: "INTEGER", nullable: false),
                MediaId = table.Column<long>(type: "INTEGER", nullable: false),
                JobId = table.Column<long>(type: "INTEGER", nullable: false),
                BlobId = table.Column<long>(type: "INTEGER", nullable: false),
                Phase = table.Column<int>(type: "INTEGER", nullable: false),
                Received = table.Column<long>(type: "INTEGER", nullable: false),
                Checked = table.Column<long>(type: "INTEGER", nullable: false),
                Digest = table.Column<byte[]>(type: "BLOB", nullable: false),
                Reserved = table.Column<long>(type: "INTEGER", nullable: false),
                Damaged = table.Column<bool>(type: "INTEGER", nullable: false),
                RefreshedLocator = table.Column<byte[]>(type: "BLOB", nullable: true),
                Preview = table.Column<int>(type: "INTEGER", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_MediaAcquisition", x => new { x.WorkspaceId, x.AccountId, x.MediaId });
                table.ForeignKey(
                    name: "FK_MediaAcquisition_ArchiveJob_WorkspaceId_AccountId_JobId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.JobId },
                    principalTable: "ArchiveJob",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_MediaAcquisition_Blob_WorkspaceId_AccountId_BlobId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.BlobId },
                    principalTable: "Blob",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_MediaAcquisition_MediaRevision_WorkspaceId_AccountId_MediaId",
                    columns: x => new { x.WorkspaceId, x.AccountId, x.MediaId },
                    principalTable: "MediaRevision",
                    principalColumns: new[] { "WorkspaceId", "AccountId", "Id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_MediaAcquisition_TelegramAccount_WorkspaceId_AccountId",
                    columns: x => new { x.WorkspaceId, x.AccountId },
                    principalTable: "TelegramAccount",
                    principalColumns: new[] { "WorkspaceId", "AccountId" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.InsertData(
            table: "ApplicationUser",
            column: "Id",
            value: 1L);

        migrationBuilder.InsertData(
            table: "Workspace",
            column: "Id",
            value: 1L);

        migrationBuilder.InsertData(
            table: "BrowserStream",
            columns: new[] { "WorkspaceId", "Epoch", "Floor", "HighWater" },
            values: new object[] { 1L, new Guid("26ffd229-cdba-4cf5-a496-359f0617af8b"), 0L, 0L });

        migrationBuilder.InsertData(
            table: "WorkspaceMembership",
            columns: new[] { "UserId", "WorkspaceId", "Active", "Revision", "Role" },
            values: new object[] { 1L, 1L, true, 0L, 1 });

        migrationBuilder.CreateIndex(
            name: "IX_ArchiveJob_Status",
            table: "ArchiveJob",
            column: "Status");

        migrationBuilder.CreateIndex(
            name: "IX_ArchiveJob_WorkspaceId_AccountId_Kind_Target",
            table: "ArchiveJob",
            columns: new[] { "WorkspaceId", "AccountId", "Kind", "Target" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_ArchiveJob_WorkspaceId_AccountId_MediaId",
            table: "ArchiveJob",
            columns: new[] { "WorkspaceId", "AccountId", "MediaId" });

        migrationBuilder.CreateIndex(
            name: "IX_ArchiveJob_WorkspaceId_AccountId_PeerId",
            table: "ArchiveJob",
            columns: new[] { "WorkspaceId", "AccountId", "PeerId" });

        migrationBuilder.CreateIndex(
            name: "IX_ArchiveJob_WorkspaceId_AccountId_Status_Kind_EligibleAt_Id",
            table: "ArchiveJob",
            columns: new[] { "WorkspaceId", "AccountId", "Status", "Kind", "EligibleAt", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_ArchiveJob_WorkspaceId_Id",
            table: "ArchiveJob",
            columns: new[] { "WorkspaceId", "Id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Blob_StorageKey",
            table: "Blob",
            column: "StorageKey",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_BrowserNotification_WorkspaceId_AccountId",
            table: "BrowserNotification",
            columns: new[] { "WorkspaceId", "AccountId" });

        migrationBuilder.CreateIndex(
            name: "IX_BrowserNotification_WorkspaceId_CommittedAt_Id",
            table: "BrowserNotification",
            columns: new[] { "WorkspaceId", "CommittedAt", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_CaptureBatch_WorkspaceId_AccountId_Delivery",
            table: "CaptureBatch",
            columns: new[] { "WorkspaceId", "AccountId", "Delivery" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_CaptureBatch_WorkspaceId_AccountId_Receipt",
            table: "CaptureBatch",
            columns: new[] { "WorkspaceId", "AccountId", "Receipt" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_CaptureInputRow_WorkspaceId_AccountId_RepeatedObservationId",
            table: "CaptureInputRow",
            columns: new[] { "WorkspaceId", "AccountId", "RepeatedObservationId" });

        migrationBuilder.CreateIndex(
            name: "IX_CaptureSelection_WorkspaceId_AccountId_InheritedFrom",
            table: "CaptureSelection",
            columns: new[] { "WorkspaceId", "AccountId", "InheritedFrom" });

        migrationBuilder.CreateIndex(
            name: "IX_CaptureSelection_WorkspaceId_AccountId_PeerId",
            table: "CaptureSelection",
            columns: new[] { "WorkspaceId", "AccountId", "PeerId" });

        migrationBuilder.CreateIndex(
            name: "IX_ChatMigration_WorkspaceId_AccountId_SuccessorId",
            table: "ChatMigration",
            columns: new[] { "WorkspaceId", "AccountId", "SuccessorId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_CoverageInterval_WorkspaceId_AccountId_BatchId",
            table: "CoverageInterval",
            columns: new[] { "WorkspaceId", "AccountId", "BatchId" });

        migrationBuilder.CreateIndex(
            name: "IX_CoverageInterval_WorkspaceId_AccountId_Reason_Id",
            table: "CoverageInterval",
            columns: new[] { "WorkspaceId", "AccountId", "Reason", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_CurrentConversation_WorkspaceId_AccountId_ObservationId",
            table: "CurrentConversation",
            columns: new[] { "WorkspaceId", "AccountId", "ObservationId" });

        migrationBuilder.CreateIndex(
            name: "IX_CurrentConversation_WorkspaceId_AccountId_PeerId_SentAt",
            table: "CurrentConversation",
            columns: new[] { "WorkspaceId", "AccountId", "PeerId", "SentAt" });

        migrationBuilder.CreateIndex(
            name: "IX_CurrentConversation_WorkspaceId_AccountId_PeerId_SourceId",
            table: "CurrentConversation",
            columns: new[] { "WorkspaceId", "AccountId", "PeerId", "SourceId" });

        migrationBuilder.CreateIndex(
            name: "IX_JobAttempt_WorkspaceId_AccountId_JobId",
            table: "JobAttempt",
            columns: new[] { "WorkspaceId", "AccountId", "JobId" },
            unique: true,
            filter: "\"Result\" IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_MediaAcquisition_WorkspaceId_AccountId_BlobId",
            table: "MediaAcquisition",
            columns: new[] { "WorkspaceId", "AccountId", "BlobId" });

        migrationBuilder.CreateIndex(
            name: "IX_MediaAcquisition_WorkspaceId_AccountId_JobId",
            table: "MediaAcquisition",
            columns: new[] { "WorkspaceId", "AccountId", "JobId" });

        migrationBuilder.CreateIndex(
            name: "IX_MediaRevision_WorkspaceId_AccountId_ObservationId_Position",
            table: "MediaRevision",
            columns: new[] { "WorkspaceId", "AccountId", "ObservationId", "Position" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Message_WorkspaceId_AccountId_PeerId_SourceId",
            table: "Message",
            columns: new[] { "WorkspaceId", "AccountId", "PeerId", "SourceId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_MessageObservationRow_WorkspaceId_AccountId_BatchId_Ordinal",
            table: "MessageObservationRow",
            columns: new[] { "WorkspaceId", "AccountId", "BatchId", "Ordinal" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_MessageObservationRow_WorkspaceId_AccountId_MessageId_Id",
            table: "MessageObservationRow",
            columns: new[] { "WorkspaceId", "AccountId", "MessageId", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_MessageObservationRow_WorkspaceId_AccountId_MessageId_StreamKind_StreamId_Pts",
            table: "MessageObservationRow",
            columns: new[] { "WorkspaceId", "AccountId", "MessageId", "StreamKind", "StreamId", "Pts" });

        migrationBuilder.CreateIndex(
            name: "IX_Peer_SearchId",
            table: "Peer",
            column: "SearchId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Peer_WorkspaceId_AccountId_Kind_SourceId",
            table: "Peer",
            columns: new[] { "WorkspaceId", "AccountId", "Kind", "SourceId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Peer_WorkspaceId_AccountId_Selected_Id",
            table: "Peer",
            columns: new[] { "WorkspaceId", "AccountId", "Selected", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_ReaderSettings_WorkspaceId_AccountId_PeerId",
            table: "ReaderSettings",
            columns: new[] { "WorkspaceId", "AccountId", "PeerId" });

        migrationBuilder.CreateIndex(
            name: "IX_SearchDocument_WorkspaceId_AccountId_MessageId",
            table: "SearchDocument",
            columns: new[] { "WorkspaceId", "AccountId", "MessageId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_SearchDocument_WorkspaceId_AccountId_ObservationId",
            table: "SearchDocument",
            columns: new[] { "WorkspaceId", "AccountId", "ObservationId" });

        migrationBuilder.CreateIndex(
            name: "IX_SearchDocument_WorkspaceId_AccountId_PeerId_Id",
            table: "SearchDocument",
            columns: new[] { "WorkspaceId", "AccountId", "PeerId", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_SecurityAuditEvent_WorkspaceId_AccountId",
            table: "SecurityAuditEvent",
            columns: new[] { "WorkspaceId", "AccountId" });

        migrationBuilder.CreateIndex(
            name: "IX_SecurityAuditEvent_WorkspaceId_ActorId",
            table: "SecurityAuditEvent",
            columns: new[] { "WorkspaceId", "ActorId" });

        migrationBuilder.CreateIndex(
            name: "IX_TelegramAccount_ActiveTelegramUserId",
            table: "TelegramAccount",
            column: "ActiveTelegramUserId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_TelegramAccount_WorkspaceId_SortName_AccountId",
            table: "TelegramAccount",
            columns: new[] { "WorkspaceId", "SortName", "AccountId" });

        migrationBuilder.CreateIndex(
            name: "IX_TelegramAccountGrant_WorkspaceId_UserId",
            table: "TelegramAccountGrant",
            columns: new[] { "WorkspaceId", "UserId" });

        migrationBuilder.CreateIndex(
            name: "IX_WorkspaceMembership_UserId",
            table: "WorkspaceMembership",
            column: "UserId");

        // Header and projections participate in the same transaction as the schema.
        migrationBuilder.Sql("PRAGMA application_id = 1414938949; PRAGMA user_version = 1;");
        CreateSearchIndex(migrationBuilder, "SearchDocument", "Id", "Body", "SearchDocumentIndex");
        CreateSearchIndex(migrationBuilder, "Peer", "SearchId", "Name", "PeerNameIndex");
    }

    private static void CreateSearchIndex(MigrationBuilder migrationBuilder, string table, string rowId, string column, string index)
    {
        migrationBuilder.Sql($"""
            CREATE VIRTUAL TABLE {index} USING fts5({column}, content='{table}', content_rowid='{rowId}');
            CREATE TRIGGER {index}_insert AFTER INSERT ON {table} BEGIN
                INSERT INTO {index}(rowid, {column}) VALUES (new.{rowId}, new.{column});
            END;
            CREATE TRIGGER {index}_change AFTER UPDATE OF {column} ON {table} WHEN new.{column} IS NOT old.{column} BEGIN
                INSERT INTO {index}({index}, rowid, {column}) VALUES ('delete', old.{rowId}, old.{column});
                INSERT INTO {index}(rowid, {column}) VALUES (new.{rowId}, new.{column});
            END;
            CREATE TRIGGER {index}_remove AFTER DELETE ON {table} BEGIN
                INSERT INTO {index}({index}, rowid, {column}) VALUES ('delete', old.{rowId}, old.{column});
            END;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("TeleVault archive migrations do not support downgrade.");
}
