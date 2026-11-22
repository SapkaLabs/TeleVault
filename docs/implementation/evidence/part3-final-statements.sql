-- First measured invocation of each synthetic operation.
-- Parameters are unexpanded. Identical statement text is grouped by first occurrence.

-- OpenEmpty
PRAGMA foreign_keys = ON;
PRAGMA synchronous = FULL;
CREATE VIRTUAL TABLE temp.fts5_check USING fts5(body);
DROP TABLE temp.fts5_check;
PRAGMA journal_mode = WAL;
PRAGMA synchronous;
PRAGMA foreign_keys;
DROP TABLE IF EXISTS __EFMigrationsLock;
SELECT COUNT(*) FROM "sqlite_master" WHERE "name" = '__EFMigrationsLock' AND "type" = 'table';
CREATE TABLE IF NOT EXISTS "__EFMigrationsLock" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK___EFMigrationsLock" PRIMARY KEY,
    "Timestamp" TEXT NOT NULL
);
INSERT OR IGNORE INTO "__EFMigrationsLock"("Id", "Timestamp") VALUES(1, '2026-11-22 19:22:01.1815486+00:00');
-- Executed 5 times
SELECT changes();
-- Executed 3 times
BEGIN IMMEDIATE;
CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    "MigrationId" TEXT NOT NULL CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY,
    "ProductVersion" TEXT NOT NULL
);
-- Executed 3 times
COMMIT;
SELECT COUNT(*) FROM "sqlite_master" WHERE "name" = '__EFMigrationsHistory' AND "type" = 'table';
SELECT "MigrationId", "ProductVersion"
FROM "__EFMigrationsHistory"
ORDER BY "MigrationId";
CREATE TABLE "ApplicationUser" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_ApplicationUser" PRIMARY KEY
);
CREATE TABLE "ArchiveStore" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_ArchiveStore" PRIMARY KEY,
    "Identity" TEXT NOT NULL,
    "MediaInitialized" INTEGER NOT NULL,
    "LastId" INTEGER NOT NULL
);
CREATE TABLE "Workspace" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Workspace" PRIMARY KEY
);
CREATE TABLE "BrowserStream" (
    "WorkspaceId" INTEGER NOT NULL CONSTRAINT "PK_BrowserStream" PRIMARY KEY,
    "Epoch" TEXT NOT NULL,
    "Floor" INTEGER NOT NULL,
    "HighWater" INTEGER NOT NULL,
    CONSTRAINT "FK_BrowserStream_Workspace_WorkspaceId" FOREIGN KEY ("WorkspaceId") REFERENCES "Workspace" ("Id") ON DELETE RESTRICT
);
CREATE TABLE "TelegramAccount" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    "SortName" TEXT NOT NULL,
    "TelegramUserId" INTEGER NULL,
    "ActiveTelegramUserId" INTEGER NULL,
    CONSTRAINT "PK_TelegramAccount" PRIMARY KEY ("WorkspaceId", "AccountId"),
    CONSTRAINT "FK_TelegramAccount_Workspace_WorkspaceId" FOREIGN KEY ("WorkspaceId") REFERENCES "Workspace" ("Id") ON DELETE RESTRICT
);
CREATE TABLE "TelegramRegistration" (
    "WorkspaceId" INTEGER NOT NULL CONSTRAINT "PK_TelegramRegistration" PRIMARY KEY,
    "Revision" TEXT NOT NULL,
    CONSTRAINT "FK_TelegramRegistration_Workspace_WorkspaceId" FOREIGN KEY ("WorkspaceId") REFERENCES "Workspace" ("Id") ON DELETE RESTRICT
);
CREATE TABLE "WorkspaceMembership" (
    "WorkspaceId" INTEGER NOT NULL,
    "UserId" INTEGER NOT NULL,
    "Role" INTEGER NOT NULL,
    "Active" INTEGER NOT NULL,
    "Revision" INTEGER NOT NULL,
    CONSTRAINT "PK_WorkspaceMembership" PRIMARY KEY ("WorkspaceId", "UserId"),
    CONSTRAINT "FK_WorkspaceMembership_ApplicationUser_UserId" FOREIGN KEY ("UserId") REFERENCES "ApplicationUser" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_WorkspaceMembership_Workspace_WorkspaceId" FOREIGN KEY ("WorkspaceId") REFERENCES "Workspace" ("Id") ON DELETE RESTRICT
);
CREATE TABLE "AccountControl" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "Generation" INTEGER NOT NULL,
    "Revision" INTEGER NOT NULL,
    "PolicyRevision" INTEGER NOT NULL,
    "SourceEnabled" INTEGER NOT NULL,
    "Paused" INTEGER NOT NULL,
    CONSTRAINT "PK_AccountControl" PRIMARY KEY ("WorkspaceId", "AccountId"),
    CONSTRAINT "FK_AccountControl_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "Blob" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "Id" INTEGER NOT NULL,
    "StorageKey" TEXT NOT NULL,
    CONSTRAINT "PK_Blob" PRIMARY KEY ("WorkspaceId", "AccountId", "Id"),
    CONSTRAINT "FK_Blob_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "BrowserNotification" (
    "WorkspaceId" INTEGER NOT NULL,
    "Id" INTEGER NOT NULL,
    "AccountId" INTEGER NULL,
    "Resource" INTEGER NOT NULL,
    "CommittedAt" INTEGER NOT NULL,
    CONSTRAINT "PK_BrowserNotification" PRIMARY KEY ("WorkspaceId", "Id"),
    CONSTRAINT "FK_BrowserNotification_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT,
    CONSTRAINT "FK_BrowserNotification_Workspace_WorkspaceId" FOREIGN KEY ("WorkspaceId") REFERENCES "Workspace" ("Id") ON DELETE RESTRICT
);
CREATE TABLE "CaptureBatch" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "Id" INTEGER NOT NULL,
    "Delivery" TEXT NOT NULL,
    "Receipt" INTEGER NULL,
    "Generation" INTEGER NOT NULL,
    "PolicyRevision" INTEGER NOT NULL,
    "ControlRevision" INTEGER NOT NULL,
    "Origin" INTEGER NOT NULL,
    "ObservedAt" INTEGER NOT NULL,
    CONSTRAINT "PK_CaptureBatch" PRIMARY KEY ("WorkspaceId", "AccountId", "Id"),
    CONSTRAINT "FK_CaptureBatch_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "CapturePolicy" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "Desired" INTEGER NOT NULL,
    "Applied" INTEGER NOT NULL,
    CONSTRAINT "PK_CapturePolicy" PRIMARY KEY ("WorkspaceId", "AccountId"),
    CONSTRAINT "FK_CapturePolicy_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "CapturePolicyRevision" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "Revision" INTEGER NOT NULL,
    "At" INTEGER NOT NULL,
    CONSTRAINT "PK_CapturePolicyRevision" PRIMARY KEY ("WorkspaceId", "AccountId", "Revision"),
    CONSTRAINT "FK_CapturePolicyRevision_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "Peer" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "Id" INTEGER NOT NULL,
    "SearchId" INTEGER NOT NULL,
    "Kind" INTEGER NOT NULL,
    "SourceId" INTEGER NOT NULL,
    "Name" TEXT NOT NULL,
    "SortName" TEXT NOT NULL,
    "Selected" INTEGER NOT NULL,
    CONSTRAINT "PK_Peer" PRIMARY KEY ("WorkspaceId", "AccountId", "Id"),
    CONSTRAINT "FK_Peer_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "SourceCheckpoint" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "Receipt" INTEGER NOT NULL,
    "Position" BLOB NOT NULL,
    "ProtectedPeers" BLOB NOT NULL,
    "Connection" INTEGER NOT NULL,
    "Generation" INTEGER NOT NULL,
    CONSTRAINT "PK_SourceCheckpoint" PRIMARY KEY ("WorkspaceId", "AccountId"),
    CONSTRAINT "FK_SourceCheckpoint_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "TelegramSession" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "Generation" INTEGER NOT NULL,
    "AttemptId" TEXT NULL,
    "Registration" TEXT NULL,
    "Revision" INTEGER NOT NULL,
    "WasPaused" INTEGER NOT NULL,
    "UnconfirmedLogin" INTEGER NOT NULL,
    "Phase" TEXT NOT NULL,
    CONSTRAINT "PK_TelegramSession" PRIMARY KEY ("WorkspaceId", "AccountId"),
    CONSTRAINT "FK_TelegramSession_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "SecurityAuditEvent" (
    "WorkspaceId" INTEGER NOT NULL,
    "Id" INTEGER NOT NULL,
    "ActorId" INTEGER NULL,
    "AccountId" INTEGER NULL,
    "Action" TEXT NOT NULL,
    "Revision" INTEGER NOT NULL,
    "At" INTEGER NOT NULL,
    CONSTRAINT "PK_SecurityAuditEvent" PRIMARY KEY ("WorkspaceId", "Id"),
    CONSTRAINT "FK_SecurityAuditEvent_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT,
    CONSTRAINT "FK_SecurityAuditEvent_WorkspaceMembership_WorkspaceId_ActorId" FOREIGN KEY ("WorkspaceId", "ActorId") REFERENCES "WorkspaceMembership" ("WorkspaceId", "UserId") ON DELETE RESTRICT,
    CONSTRAINT "FK_SecurityAuditEvent_Workspace_WorkspaceId" FOREIGN KEY ("WorkspaceId") REFERENCES "Workspace" ("Id") ON DELETE RESTRICT
);
CREATE TABLE "TelegramAccountGrant" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "UserId" INTEGER NOT NULL,
    CONSTRAINT "PK_TelegramAccountGrant" PRIMARY KEY ("WorkspaceId", "AccountId", "UserId"),
    CONSTRAINT "FK_TelegramAccountGrant_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT,
    CONSTRAINT "FK_TelegramAccountGrant_WorkspaceMembership_WorkspaceId_UserId" FOREIGN KEY ("WorkspaceId", "UserId") REFERENCES "WorkspaceMembership" ("WorkspaceId", "UserId") ON DELETE RESTRICT
);
CREATE TABLE "VerifiedChunk" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "BlobId" INTEGER NOT NULL,
    "Offset" INTEGER NOT NULL,
    "Length" INTEGER NOT NULL,
    "Digest" BLOB NOT NULL,
    CONSTRAINT "PK_VerifiedChunk" PRIMARY KEY ("WorkspaceId", "AccountId", "BlobId", "Offset"),
    CONSTRAINT "FK_VerifiedChunk_Blob_WorkspaceId_AccountId_BlobId" FOREIGN KEY ("WorkspaceId", "AccountId", "BlobId") REFERENCES "Blob" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_VerifiedChunk_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "CoverageInterval" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "Id" INTEGER NOT NULL,
    "BatchId" INTEGER NULL,
    "At" INTEGER NOT NULL,
    "Reason" INTEGER NOT NULL,
    CONSTRAINT "PK_CoverageInterval" PRIMARY KEY ("WorkspaceId", "AccountId", "Id"),
    CONSTRAINT "FK_CoverageInterval_CaptureBatch_WorkspaceId_AccountId_BatchId" FOREIGN KEY ("WorkspaceId", "AccountId", "BatchId") REFERENCES "CaptureBatch" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_CoverageInterval_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "CaptureSelection" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "Revision" INTEGER NOT NULL,
    "PeerId" INTEGER NOT NULL,
    "Selected" INTEGER NOT NULL,
    "InheritedFrom" INTEGER NULL,
    CONSTRAINT "PK_CaptureSelection" PRIMARY KEY ("WorkspaceId", "AccountId", "Revision", "PeerId"),
    CONSTRAINT "FK_CaptureSelection_CapturePolicyRevision_WorkspaceId_AccountId_Revision" FOREIGN KEY ("WorkspaceId", "AccountId", "Revision") REFERENCES "CapturePolicyRevision" ("WorkspaceId", "AccountId", "Revision") ON DELETE RESTRICT,
    CONSTRAINT "FK_CaptureSelection_Peer_WorkspaceId_AccountId_InheritedFrom" FOREIGN KEY ("WorkspaceId", "AccountId", "InheritedFrom") REFERENCES "Peer" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_CaptureSelection_Peer_WorkspaceId_AccountId_PeerId" FOREIGN KEY ("WorkspaceId", "AccountId", "PeerId") REFERENCES "Peer" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_CaptureSelection_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "ChatMigration" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "PredecessorId" INTEGER NOT NULL,
    "SuccessorId" INTEGER NULL,
    "State" INTEGER NOT NULL,
    "ObservedAt" INTEGER NOT NULL,
    "Evidence" BLOB NOT NULL,
    CONSTRAINT "PK_ChatMigration" PRIMARY KEY ("WorkspaceId", "AccountId", "PredecessorId"),
    CONSTRAINT "FK_ChatMigration_Peer_WorkspaceId_AccountId_PredecessorId" FOREIGN KEY ("WorkspaceId", "AccountId", "PredecessorId") REFERENCES "Peer" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_ChatMigration_Peer_WorkspaceId_AccountId_SuccessorId" FOREIGN KEY ("WorkspaceId", "AccountId", "SuccessorId") REFERENCES "Peer" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_ChatMigration_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "Message" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "Id" INTEGER NOT NULL,
    "PeerId" INTEGER NOT NULL,
    "SourceId" INTEGER NOT NULL,
    CONSTRAINT "PK_Message" PRIMARY KEY ("WorkspaceId", "AccountId", "Id"),
    CONSTRAINT "FK_Message_Peer_WorkspaceId_AccountId_PeerId" FOREIGN KEY ("WorkspaceId", "AccountId", "PeerId") REFERENCES "Peer" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_Message_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "ReaderSettings" (
    "WorkspaceId" INTEGER NOT NULL,
    "UserId" INTEGER NOT NULL,
    "AccountId" INTEGER NULL,
    "PeerId" INTEGER NULL,
    "Theme" INTEGER NOT NULL,
    "Revision" INTEGER NOT NULL,
    CONSTRAINT "PK_ReaderSettings" PRIMARY KEY ("WorkspaceId", "UserId"),
    CONSTRAINT "FK_ReaderSettings_Peer_WorkspaceId_AccountId_PeerId" FOREIGN KEY ("WorkspaceId", "AccountId", "PeerId") REFERENCES "Peer" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_ReaderSettings_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT,
    CONSTRAINT "FK_ReaderSettings_WorkspaceMembership_WorkspaceId_UserId" FOREIGN KEY ("WorkspaceId", "UserId") REFERENCES "WorkspaceMembership" ("WorkspaceId", "UserId") ON DELETE RESTRICT,
    CONSTRAINT "FK_ReaderSettings_Workspace_WorkspaceId" FOREIGN KEY ("WorkspaceId") REFERENCES "Workspace" ("Id") ON DELETE RESTRICT
);
CREATE TABLE "ArchiveJob" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "Id" INTEGER NOT NULL,
    "Kind" INTEGER NOT NULL,
    "Target" TEXT NOT NULL,
    "PeerId" INTEGER NOT NULL,
    "MediaId" INTEGER NULL,
    "Status" INTEGER NOT NULL,
    "Condition" INTEGER NULL,
    "Progress" INTEGER NOT NULL,
    "Failures" INTEGER NOT NULL,
    "EligibleAt" INTEGER NOT NULL,
    "Episode" INTEGER NOT NULL,
    "AttemptId" INTEGER NULL,
    CONSTRAINT "PK_ArchiveJob" PRIMARY KEY ("WorkspaceId", "AccountId", "Id"),
    CONSTRAINT "FK_ArchiveJob_Peer_WorkspaceId_AccountId_PeerId" FOREIGN KEY ("WorkspaceId", "AccountId", "PeerId") REFERENCES "Peer" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_ArchiveJob_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT,
    CONSTRAINT "FK_ArchiveJob_MediaRevision_WorkspaceId_AccountId_MediaId" FOREIGN KEY ("WorkspaceId", "AccountId", "MediaId") REFERENCES "MediaRevision" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT
);
CREATE TABLE "BackfillCursor" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "JobId" INTEGER NOT NULL,
    "NextBefore" INTEGER NOT NULL,
    "UpperBound" INTEGER NOT NULL,
    CONSTRAINT "PK_BackfillCursor" PRIMARY KEY ("WorkspaceId", "AccountId", "JobId"),
    CONSTRAINT "FK_BackfillCursor_ArchiveJob_WorkspaceId_AccountId_JobId" FOREIGN KEY ("WorkspaceId", "AccountId", "JobId") REFERENCES "ArchiveJob" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_BackfillCursor_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "JobAttempt" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "JobId" INTEGER NOT NULL,
    "Id" INTEGER NOT NULL,
    "Owner" TEXT NOT NULL,
    "Generation" INTEGER NOT NULL,
    "PolicyRevision" INTEGER NOT NULL,
    "ControlRevision" INTEGER NOT NULL,
    "Episode" INTEGER NOT NULL,
    "ExpiresAt" INTEGER NOT NULL,
    "Result" INTEGER NULL,
    CONSTRAINT "PK_JobAttempt" PRIMARY KEY ("WorkspaceId", "AccountId", "JobId", "Id"),
    CONSTRAINT "FK_JobAttempt_ArchiveJob_WorkspaceId_AccountId_JobId" FOREIGN KEY ("WorkspaceId", "AccountId", "JobId") REFERENCES "ArchiveJob" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_JobAttempt_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "CaptureInputRow" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "BatchId" INTEGER NOT NULL,
    "Ordinal" INTEGER NOT NULL,
    "Outcome" INTEGER NOT NULL,
    "PeerKind" INTEGER NULL,
    "SourcePeerId" INTEGER NULL,
    "SourceMessageId" INTEGER NULL,
    "RepeatedObservationId" INTEGER NULL,
    "ProtectedEvidence" BLOB NULL,
    CONSTRAINT "PK_CaptureInputRow" PRIMARY KEY ("WorkspaceId", "AccountId", "BatchId", "Ordinal"),
    CONSTRAINT "FK_CaptureInputRow_CaptureBatch_WorkspaceId_AccountId_BatchId" FOREIGN KEY ("WorkspaceId", "AccountId", "BatchId") REFERENCES "CaptureBatch" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_CaptureInputRow_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT,
    CONSTRAINT "FK_CaptureInputRow_MessageObservationRow_WorkspaceId_AccountId_RepeatedObservationId" FOREIGN KEY ("WorkspaceId", "AccountId", "RepeatedObservationId") REFERENCES "MessageObservationRow" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT
);
CREATE TABLE "MessageObservationRow" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "Id" INTEGER NOT NULL,
    "MessageId" INTEGER NOT NULL,
    "BatchId" INTEGER NOT NULL,
    "Ordinal" INTEGER NOT NULL,
    "Disposition" INTEGER NOT NULL,
    "StreamKind" INTEGER NULL,
    "StreamId" INTEGER NULL,
    "Pts" INTEGER NULL,
    "SourceIdentity" BLOB NOT NULL,
    "Deleted" INTEGER NOT NULL,
    "Body" TEXT NULL,
    "SentAt" INTEGER NULL,
    "EditedAt" INTEGER NULL,
    "SenderKind" INTEGER NULL,
    "SenderId" INTEGER NULL,
    "SenderDisplay" TEXT NULL,
    "Outgoing" INTEGER NULL,
    "ReplyTo" INTEGER NULL,
    CONSTRAINT "PK_MessageObservationRow" PRIMARY KEY ("WorkspaceId", "AccountId", "Id"),
    CONSTRAINT "FK_MessageObservationRow_CaptureBatch_WorkspaceId_AccountId_BatchId" FOREIGN KEY ("WorkspaceId", "AccountId", "BatchId") REFERENCES "CaptureBatch" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_MessageObservationRow_CaptureInputRow_WorkspaceId_AccountId_BatchId_Ordinal" FOREIGN KEY ("WorkspaceId", "AccountId", "BatchId", "Ordinal") REFERENCES "CaptureInputRow" ("WorkspaceId", "AccountId", "BatchId", "Ordinal") ON DELETE RESTRICT,
    CONSTRAINT "FK_MessageObservationRow_Message_WorkspaceId_AccountId_MessageId" FOREIGN KEY ("WorkspaceId", "AccountId", "MessageId") REFERENCES "Message" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_MessageObservationRow_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "CurrentConversation" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "MessageId" INTEGER NOT NULL,
    "PeerId" INTEGER NOT NULL,
    "SourceId" INTEGER NOT NULL,
    "ObservationId" INTEGER NOT NULL,
    "SentAt" INTEGER NULL,
    CONSTRAINT "PK_CurrentConversation" PRIMARY KEY ("WorkspaceId", "AccountId", "MessageId"),
    CONSTRAINT "FK_CurrentConversation_MessageObservationRow_WorkspaceId_AccountId_ObservationId" FOREIGN KEY ("WorkspaceId", "AccountId", "ObservationId") REFERENCES "MessageObservationRow" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_CurrentConversation_Message_WorkspaceId_AccountId_MessageId" FOREIGN KEY ("WorkspaceId", "AccountId", "MessageId") REFERENCES "Message" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_CurrentConversation_Peer_WorkspaceId_AccountId_PeerId" FOREIGN KEY ("WorkspaceId", "AccountId", "PeerId") REFERENCES "Peer" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_CurrentConversation_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "MediaRevision" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "Id" INTEGER NOT NULL,
    "ObservationId" INTEGER NOT NULL,
    "Position" INTEGER NOT NULL,
    "Kind" INTEGER NOT NULL,
    "SourceId" INTEGER NULL,
    "Mime" TEXT NULL,
    "FileName" TEXT NULL,
    "Length" INTEGER NULL,
    "ProtectedLocator" BLOB NULL,
    "ProtectedMetadata" BLOB NULL,
    CONSTRAINT "PK_MediaRevision" PRIMARY KEY ("WorkspaceId", "AccountId", "Id"),
    CONSTRAINT "FK_MediaRevision_MessageObservationRow_WorkspaceId_AccountId_ObservationId" FOREIGN KEY ("WorkspaceId", "AccountId", "ObservationId") REFERENCES "MessageObservationRow" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_MediaRevision_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "ObservationResolution" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "ObservationId" INTEGER NOT NULL,
    "Id" INTEGER NOT NULL,
    "Disposition" INTEGER NOT NULL,
    "Evidence" BLOB NOT NULL,
    "At" INTEGER NOT NULL,
    CONSTRAINT "PK_ObservationResolution" PRIMARY KEY ("WorkspaceId", "AccountId", "ObservationId", "Id"),
    CONSTRAINT "FK_ObservationResolution_MessageObservationRow_WorkspaceId_AccountId_ObservationId" FOREIGN KEY ("WorkspaceId", "AccountId", "ObservationId") REFERENCES "MessageObservationRow" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_ObservationResolution_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "SearchDocument" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_SearchDocument" PRIMARY KEY,
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "PeerId" INTEGER NOT NULL,
    "MessageId" INTEGER NOT NULL,
    "SourceId" INTEGER NOT NULL,
    "ObservationId" INTEGER NOT NULL,
    "Body" TEXT NOT NULL,
    "Deleted" INTEGER NOT NULL,
    "SentAt" INTEGER NULL,
    CONSTRAINT "FK_SearchDocument_MessageObservationRow_WorkspaceId_AccountId_ObservationId" FOREIGN KEY ("WorkspaceId", "AccountId", "ObservationId") REFERENCES "MessageObservationRow" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_SearchDocument_Message_WorkspaceId_AccountId_MessageId" FOREIGN KEY ("WorkspaceId", "AccountId", "MessageId") REFERENCES "Message" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_SearchDocument_Peer_WorkspaceId_AccountId_PeerId" FOREIGN KEY ("WorkspaceId", "AccountId", "PeerId") REFERENCES "Peer" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_SearchDocument_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
CREATE TABLE "MediaAcquisition" (
    "WorkspaceId" INTEGER NOT NULL,
    "AccountId" INTEGER NOT NULL,
    "MediaId" INTEGER NOT NULL,
    "JobId" INTEGER NOT NULL,
    "BlobId" INTEGER NOT NULL,
    "Phase" INTEGER NOT NULL,
    "Received" INTEGER NOT NULL,
    "Checked" INTEGER NOT NULL,
    "Digest" BLOB NOT NULL,
    "Reserved" INTEGER NOT NULL,
    "Damaged" INTEGER NOT NULL,
    "RefreshedLocator" BLOB NULL,
    "Preview" INTEGER NULL,
    CONSTRAINT "PK_MediaAcquisition" PRIMARY KEY ("WorkspaceId", "AccountId", "MediaId"),
    CONSTRAINT "FK_MediaAcquisition_ArchiveJob_WorkspaceId_AccountId_JobId" FOREIGN KEY ("WorkspaceId", "AccountId", "JobId") REFERENCES "ArchiveJob" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_MediaAcquisition_Blob_WorkspaceId_AccountId_BlobId" FOREIGN KEY ("WorkspaceId", "AccountId", "BlobId") REFERENCES "Blob" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_MediaAcquisition_MediaRevision_WorkspaceId_AccountId_MediaId" FOREIGN KEY ("WorkspaceId", "AccountId", "MediaId") REFERENCES "MediaRevision" ("WorkspaceId", "AccountId", "Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_MediaAcquisition_TelegramAccount_WorkspaceId_AccountId" FOREIGN KEY ("WorkspaceId", "AccountId") REFERENCES "TelegramAccount" ("WorkspaceId", "AccountId") ON DELETE RESTRICT
);
INSERT INTO "ApplicationUser" ("Id")
VALUES (1);
INSERT INTO "Workspace" ("Id")
VALUES (1);
INSERT INTO "BrowserStream" ("WorkspaceId", "Epoch", "Floor", "HighWater")
VALUES (1, '26FFD229-CDBA-4CF5-A496-359F0617AF8B', 0, 0);
INSERT INTO "WorkspaceMembership" ("UserId", "WorkspaceId", "Active", "Revision", "Role")
VALUES (1, 1, 1, 0, 1);
CREATE INDEX "IX_ArchiveJob_Status" ON "ArchiveJob" ("Status");
CREATE UNIQUE INDEX "IX_ArchiveJob_WorkspaceId_AccountId_Kind_Target" ON "ArchiveJob" ("WorkspaceId", "AccountId", "Kind", "Target");
CREATE INDEX "IX_ArchiveJob_WorkspaceId_AccountId_MediaId" ON "ArchiveJob" ("WorkspaceId", "AccountId", "MediaId");
CREATE INDEX "IX_ArchiveJob_WorkspaceId_AccountId_PeerId" ON "ArchiveJob" ("WorkspaceId", "AccountId", "PeerId");
CREATE INDEX "IX_ArchiveJob_WorkspaceId_AccountId_Status_Kind_EligibleAt_Id" ON "ArchiveJob" ("WorkspaceId", "AccountId", "Status", "Kind", "EligibleAt", "Id");
CREATE UNIQUE INDEX "IX_ArchiveJob_WorkspaceId_Id" ON "ArchiveJob" ("WorkspaceId", "Id");
CREATE UNIQUE INDEX "IX_Blob_StorageKey" ON "Blob" ("StorageKey");
CREATE INDEX "IX_BrowserNotification_WorkspaceId_AccountId" ON "BrowserNotification" ("WorkspaceId", "AccountId");
CREATE INDEX "IX_BrowserNotification_WorkspaceId_CommittedAt_Id" ON "BrowserNotification" ("WorkspaceId", "CommittedAt", "Id");
CREATE UNIQUE INDEX "IX_CaptureBatch_WorkspaceId_AccountId_Delivery" ON "CaptureBatch" ("WorkspaceId", "AccountId", "Delivery");
CREATE UNIQUE INDEX "IX_CaptureBatch_WorkspaceId_AccountId_Receipt" ON "CaptureBatch" ("WorkspaceId", "AccountId", "Receipt");
CREATE INDEX "IX_CaptureInputRow_WorkspaceId_AccountId_RepeatedObservationId" ON "CaptureInputRow" ("WorkspaceId", "AccountId", "RepeatedObservationId");
CREATE INDEX "IX_CaptureSelection_WorkspaceId_AccountId_InheritedFrom" ON "CaptureSelection" ("WorkspaceId", "AccountId", "InheritedFrom");
CREATE INDEX "IX_CaptureSelection_WorkspaceId_AccountId_PeerId" ON "CaptureSelection" ("WorkspaceId", "AccountId", "PeerId");
CREATE UNIQUE INDEX "IX_ChatMigration_WorkspaceId_AccountId_SuccessorId" ON "ChatMigration" ("WorkspaceId", "AccountId", "SuccessorId");
CREATE INDEX "IX_CoverageInterval_WorkspaceId_AccountId_BatchId" ON "CoverageInterval" ("WorkspaceId", "AccountId", "BatchId");
CREATE INDEX "IX_CoverageInterval_WorkspaceId_AccountId_Reason_Id" ON "CoverageInterval" ("WorkspaceId", "AccountId", "Reason", "Id");
CREATE INDEX "IX_CurrentConversation_WorkspaceId_AccountId_ObservationId" ON "CurrentConversation" ("WorkspaceId", "AccountId", "ObservationId");
CREATE INDEX "IX_CurrentConversation_WorkspaceId_AccountId_PeerId_SentAt" ON "CurrentConversation" ("WorkspaceId", "AccountId", "PeerId", "SentAt");
CREATE INDEX "IX_CurrentConversation_WorkspaceId_AccountId_PeerId_SourceId" ON "CurrentConversation" ("WorkspaceId", "AccountId", "PeerId", "SourceId");
CREATE UNIQUE INDEX "IX_JobAttempt_WorkspaceId_AccountId_JobId" ON "JobAttempt" ("WorkspaceId", "AccountId", "JobId") WHERE "Result" IS NULL;
CREATE INDEX "IX_MediaAcquisition_WorkspaceId_AccountId_BlobId" ON "MediaAcquisition" ("WorkspaceId", "AccountId", "BlobId");
CREATE INDEX "IX_MediaAcquisition_WorkspaceId_AccountId_JobId" ON "MediaAcquisition" ("WorkspaceId", "AccountId", "JobId");
CREATE UNIQUE INDEX "IX_MediaRevision_WorkspaceId_AccountId_ObservationId_Position" ON "MediaRevision" ("WorkspaceId", "AccountId", "ObservationId", "Position");
CREATE UNIQUE INDEX "IX_Message_WorkspaceId_AccountId_PeerId_SourceId" ON "Message" ("WorkspaceId", "AccountId", "PeerId", "SourceId");
CREATE UNIQUE INDEX "IX_MessageObservationRow_WorkspaceId_AccountId_BatchId_Ordinal" ON "MessageObservationRow" ("WorkspaceId", "AccountId", "BatchId", "Ordinal");
CREATE INDEX "IX_MessageObservationRow_WorkspaceId_AccountId_MessageId_Id" ON "MessageObservationRow" ("WorkspaceId", "AccountId", "MessageId", "Id");
CREATE INDEX "IX_MessageObservationRow_WorkspaceId_AccountId_MessageId_StreamKind_StreamId_Pts" ON "MessageObservationRow" ("WorkspaceId", "AccountId", "MessageId", "StreamKind", "StreamId", "Pts");
CREATE UNIQUE INDEX "IX_Peer_SearchId" ON "Peer" ("SearchId");
CREATE UNIQUE INDEX "IX_Peer_WorkspaceId_AccountId_Kind_SourceId" ON "Peer" ("WorkspaceId", "AccountId", "Kind", "SourceId");
CREATE INDEX "IX_Peer_WorkspaceId_AccountId_Selected_Id" ON "Peer" ("WorkspaceId", "AccountId", "Selected", "Id");
CREATE INDEX "IX_ReaderSettings_WorkspaceId_AccountId_PeerId" ON "ReaderSettings" ("WorkspaceId", "AccountId", "PeerId");
CREATE UNIQUE INDEX "IX_SearchDocument_WorkspaceId_AccountId_MessageId" ON "SearchDocument" ("WorkspaceId", "AccountId", "MessageId");
CREATE INDEX "IX_SearchDocument_WorkspaceId_AccountId_ObservationId" ON "SearchDocument" ("WorkspaceId", "AccountId", "ObservationId");
CREATE INDEX "IX_SearchDocument_WorkspaceId_AccountId_PeerId_Id" ON "SearchDocument" ("WorkspaceId", "AccountId", "PeerId", "Id");
CREATE INDEX "IX_SecurityAuditEvent_WorkspaceId_AccountId" ON "SecurityAuditEvent" ("WorkspaceId", "AccountId");
CREATE INDEX "IX_SecurityAuditEvent_WorkspaceId_ActorId" ON "SecurityAuditEvent" ("WorkspaceId", "ActorId");
CREATE UNIQUE INDEX "IX_TelegramAccount_ActiveTelegramUserId" ON "TelegramAccount" ("ActiveTelegramUserId");
CREATE INDEX "IX_TelegramAccount_WorkspaceId_SortName_AccountId" ON "TelegramAccount" ("WorkspaceId", "SortName", "AccountId");
CREATE INDEX "IX_TelegramAccountGrant_WorkspaceId_UserId" ON "TelegramAccountGrant" ("WorkspaceId", "UserId");
CREATE INDEX "IX_WorkspaceMembership_UserId" ON "WorkspaceMembership" ("UserId");
PRAGMA application_id = 1414938949;
PRAGMA user_version = 1;
CREATE VIRTUAL TABLE SearchDocumentIndex USING fts5(Body, content='SearchDocument', content_rowid='Id');
CREATE TRIGGER SearchDocumentIndex_insert AFTER INSERT ON SearchDocument BEGIN
    INSERT INTO SearchDocumentIndex(rowid, Body) VALUES (new.Id, new.Body);
END;
CREATE TRIGGER SearchDocumentIndex_change AFTER UPDATE OF Body ON SearchDocument WHEN new.Body IS NOT old.Body BEGIN
    INSERT INTO SearchDocumentIndex(SearchDocumentIndex, rowid, Body) VALUES ('delete', old.Id, old.Body);
    INSERT INTO SearchDocumentIndex(rowid, Body) VALUES (new.Id, new.Body);
END;
CREATE TRIGGER SearchDocumentIndex_remove AFTER DELETE ON SearchDocument BEGIN
    INSERT INTO SearchDocumentIndex(SearchDocumentIndex, rowid, Body) VALUES ('delete', old.Id, old.Body);
END;
CREATE VIRTUAL TABLE PeerNameIndex USING fts5(Name, content='Peer', content_rowid='SearchId');
CREATE TRIGGER PeerNameIndex_insert AFTER INSERT ON Peer BEGIN
    INSERT INTO PeerNameIndex(rowid, Name) VALUES (new.SearchId, new.Name);
END;
CREATE TRIGGER PeerNameIndex_change AFTER UPDATE OF Name ON Peer WHEN new.Name IS NOT old.Name BEGIN
    INSERT INTO PeerNameIndex(PeerNameIndex, rowid, Name) VALUES ('delete', old.SearchId, old.Name);
    INSERT INTO PeerNameIndex(rowid, Name) VALUES (new.SearchId, new.Name);
END;
CREATE TRIGGER PeerNameIndex_remove AFTER DELETE ON Peer BEGIN
    INSERT INTO PeerNameIndex(PeerNameIndex, rowid, Name) VALUES ('delete', old.SearchId, old.Name);
END;
INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261122190209_InitialArchive', '11.0.0');
DELETE FROM "__EFMigrationsLock";
SELECT EXISTS (
    SELECT 1
    FROM "ArchiveStore" AS "a");
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
LIMIT 2;
SAVEPOINT "__EFSavePoint";
INSERT INTO "ArchiveStore" ("Id", "Identity", "LastId", "MediaInitialized")
VALUES (@p0, @p1, @p2, @p3);
UPDATE "BrowserStream" SET "Epoch" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
RELEASE SAVEPOINT "__EFSavePoint";

-- Open
-- Executed 2 times
PRAGMA application_id;
-- Executed 2 times
PRAGMA user_version;
-- Executed 2 times
SELECT COUNT(*) FROM "sqlite_master" WHERE "name" = '__EFMigrationsHistory' AND "type" = 'table';
-- Executed 2 times
SELECT "MigrationId", "ProductVersion"
FROM "__EFMigrationsHistory"
ORDER BY "MigrationId";
-- Executed 2 times
SELECT "a"."Id", "a"."Identity", "a"."LastId", "a"."MediaInitialized"
FROM "ArchiveStore" AS "a"
LIMIT 2;
PRAGMA foreign_keys = ON;
PRAGMA synchronous = FULL;
CREATE VIRTUAL TABLE temp.fts5_check USING fts5(body);
DROP TABLE temp.fts5_check;
PRAGMA journal_mode = WAL;
PRAGMA synchronous;
PRAGMA foreign_keys;

-- VerifyOfflineSnapshot
PRAGMA application_id;
PRAGMA user_version;
SELECT COUNT(*) FROM "sqlite_master" WHERE "name" = '__EFMigrationsHistory' AND "type" = 'table';
SELECT "MigrationId", "ProductVersion"
FROM "__EFMigrationsHistory"
ORDER BY "MigrationId";
-- Executed 2 times
SELECT "a"."Id", "a"."Identity", "a"."LastId", "a"."MediaInitialized"
FROM "ArchiveStore" AS "a"
LIMIT 2;
SELECT k, v FROM 'main'.'PeerNameIndex_config';
SELECT k, v FROM 'main'.'SearchDocumentIndex_config';
PRAGMA integrity_check(1);
PRAGMA foreign_key_check;
SELECT "m0"."WorkspaceId", "m0"."AccountId", "m0"."MediaId", "m0"."BlobId", "m0"."Checked", "m0"."Damaged", "m0"."Digest", "m0"."JobId", "m0"."Phase", "m0"."Preview", "m0"."Received", "m0"."RefreshedLocator", "m0"."Reserved", "b"."WorkspaceId", "b"."AccountId", "b"."Id", "b"."StorageKey"
FROM (
    SELECT "m"."WorkspaceId", "m"."AccountId", "m"."MediaId", "m"."BlobId", "m"."Checked", "m"."Damaged", "m"."Digest", "m"."JobId", "m"."Phase", "m"."Preview", "m"."Received", "m"."RefreshedLocator", "m"."Reserved"
    FROM "MediaAcquisition" AS "m"
    WHERE "m"."BlobId" > @after
    ORDER BY "m"."BlobId"
    LIMIT @p
) AS "m0"
INNER JOIN "Blob" AS "b" ON "m0"."WorkspaceId" = "b"."WorkspaceId" AND "m0"."AccountId" = "b"."AccountId" AND "m0"."BlobId" = "b"."Id"
ORDER BY "m0"."BlobId";

-- CreateTelegramAccount
BEGIN IMMEDIATE;
SELECT "t"."AccountId"
FROM "TelegramAccount" AS "t"
WHERE "t"."WorkspaceId" = @workspace
ORDER BY "t"."AccountId" DESC
LIMIT 1;
SELECT EXISTS (
    SELECT 1
    FROM "WorkspaceMembership" AS "w"
    WHERE "w"."WorkspaceId" = @workspace AND "w"."UserId" = 1 AND "w"."Active");
SELECT "a"."Id", "a"."Identity", "a"."LastId", "a"."MediaInitialized"
FROM "ArchiveStore" AS "a"
WHERE "a"."Id" = 1
LIMIT 2;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
UPDATE "ArchiveStore" SET "LastId" = @p0
WHERE "Id" = @p1
RETURNING 1;
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
INSERT INTO "TelegramAccount" ("AccountId", "WorkspaceId", "ActiveTelegramUserId", "Name", "SortName", "TelegramUserId")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5);
INSERT INTO "AccountControl" ("AccountId", "WorkspaceId", "Generation", "Paused", "PolicyRevision", "Revision", "SourceEnabled")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6);
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
INSERT INTO "CapturePolicy" ("AccountId", "WorkspaceId", "Applied", "Desired")
VALUES (@p0, @p1, @p2, @p3);
INSERT INTO "SecurityAuditEvent" ("Id", "WorkspaceId", "AccountId", "Action", "ActorId", "At", "Revision")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6);
INSERT INTO "TelegramAccountGrant" ("AccountId", "UserId", "WorkspaceId")
VALUES (@p0, @p1, @p2);
INSERT INTO "TelegramSession" ("AccountId", "WorkspaceId", "AttemptId", "Generation", "Phase", "Registration", "Revision", "UnconfirmedLogin", "WasPaused")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8);
COMMIT;

-- TrySaveTelegramAuthorization
BEGIN IMMEDIATE;
SELECT "t"."WorkspaceId", "t"."AccountId", "t"."ActiveTelegramUserId", "t"."Name", "t"."SortName", "t"."TelegramUserId", "t0"."WorkspaceId", "t0"."AccountId", "t0"."AttemptId", "t0"."Generation", "t0"."Phase", "t0"."Registration", "t0"."Revision", "t0"."UnconfirmedLogin", "t0"."WasPaused", "a"."WorkspaceId", "a"."AccountId", "a"."Generation", "a"."Paused", "a"."PolicyRevision", "a"."Revision", "a"."SourceEnabled"
FROM "TelegramAccount" AS "t"
LEFT JOIN "TelegramSession" AS "t0" ON "t"."WorkspaceId" = "t0"."WorkspaceId" AND "t"."AccountId" = "t0"."AccountId"
LEFT JOIN "AccountControl" AS "a" ON "t"."WorkspaceId" = "a"."WorkspaceId" AND "t"."AccountId" = "a"."AccountId"
WHERE "t"."WorkspaceId" = @workspace AND "t"."AccountId" = @account
LIMIT 2;
SELECT "t"."WorkspaceId", "t"."Revision"
FROM "TelegramRegistration" AS "t"
WHERE "t"."WorkspaceId" = @workspace
LIMIT 2;
SELECT EXISTS (
    SELECT 1
    FROM "TelegramAccount" AS "t"
    WHERE "t"."ActiveTelegramUserId" = @userId AND ("t"."WorkspaceId" <> @row_WorkspaceId OR "t"."AccountId" <> @row_AccountId));
UPDATE "JobAttempt" AS "j"
SET "Result" = @p
WHERE "j"."WorkspaceId" = @workspace AND "j"."AccountId" = @account AND "j"."Result" IS NULL AND EXISTS (
    SELECT 1
    FROM "ArchiveJob" AS "a"
    WHERE "a"."WorkspaceId" = @workspace2 AND "a"."AccountId" = @account3 AND "a"."Status" = 2 AND "a"."Id" = "j"."JobId");
UPDATE "ArchiveJob" AS "a"
SET "Status" = @p,
    "AttemptId" = NULL
WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Status" = 2;
UPDATE "MediaAcquisition" AS "m"
SET "Reserved" = @p
WHERE "m"."WorkspaceId" = @workspace AND "m"."AccountId" = @account AND "m"."Reserved" > 0;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
-- Executed 2 times
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
SELECT "a"."Id", "a"."Identity", "a"."LastId", "a"."MediaInitialized"
FROM "ArchiveStore" AS "a"
WHERE "a"."Id" = 1
LIMIT 2;
UPDATE "AccountControl" SET "Generation" = @p0, "Revision" = @p1, "SourceEnabled" = @p2
WHERE "AccountId" = @p3 AND "WorkspaceId" = @p4
RETURNING 1;
UPDATE "ArchiveStore" SET "LastId" = @p0
WHERE "Id" = @p1
RETURNING 1;
-- Executed 2 times
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
INSERT INTO "SecurityAuditEvent" ("Id", "WorkspaceId", "AccountId", "Action", "ActorId", "At", "Revision")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6);
UPDATE "TelegramAccount" SET "ActiveTelegramUserId" = @p0, "TelegramUserId" = @p1
WHERE "AccountId" = @p2 AND "WorkspaceId" = @p3
RETURNING 1;
UPDATE "TelegramSession" SET "Generation" = @p0, "Phase" = @p1, "Registration" = @p2, "Revision" = @p3
WHERE "AccountId" = @p4 AND "WorkspaceId" = @p5
RETURNING 1;
COMMIT;

-- TryPublishTelegramDiscovery
BEGIN IMMEDIATE;
SELECT EXISTS (
    SELECT 1
    FROM "AccountControl" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Generation" = @generation AND "a"."Revision" = @control AND "a"."PolicyRevision" = @policy AND "a"."SourceEnabled" AND NOT ("a"."Paused"));
SELECT "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId"
FROM "Peer" AS "p"
WHERE "p"."WorkspaceId" = @workspace AND "p"."AccountId" = @account AND "p"."SourceId" = @sourceIds1;
SELECT "p"."Id"
FROM "Peer" AS "p"
WHERE "p"."WorkspaceId" = @workspace AND "p"."AccountId" = @account
ORDER BY "p"."Id" DESC
LIMIT 1;
SELECT "a"."Id", "a"."Identity", "a"."LastId", "a"."MediaInitialized"
FROM "ArchiveStore" AS "a"
WHERE "a"."Id" = 1
LIMIT 2;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
UPDATE "ArchiveStore" SET "LastId" = @p0
WHERE "Id" = @p1
RETURNING 1;
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
INSERT INTO "Peer" ("AccountId", "Id", "WorkspaceId", "Kind", "Name", "SearchId", "Selected", "SortName", "SourceId")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8);
COMMIT;

-- TrySetTelegramSelection
BEGIN IMMEDIATE;
SELECT "c"."WorkspaceId", "c"."AccountId", "c"."Applied", "c"."Desired"
FROM "CapturePolicy" AS "c"
WHERE "c"."WorkspaceId" = @workspace AND "c"."AccountId" = @account
LIMIT 2;
SELECT "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId"
FROM "Peer" AS "p"
WHERE "p"."WorkspaceId" = @workspace AND "p"."AccountId" = @account AND "p"."Id" = @ids1;
SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Generation", "a"."Paused", "a"."PolicyRevision", "a"."Revision", "a"."SourceEnabled"
FROM "AccountControl" AS "a"
WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account
LIMIT 2;
UPDATE "JobAttempt" AS "j"
SET "Result" = @p
WHERE "j"."WorkspaceId" = @workspace AND "j"."AccountId" = @account AND "j"."Result" IS NULL AND EXISTS (
    SELECT 1
    FROM "ArchiveJob" AS "a"
    WHERE "a"."WorkspaceId" = @workspace2 AND "a"."AccountId" = @account3 AND "a"."Status" = 2 AND "a"."Id" = "j"."JobId");
UPDATE "ArchiveJob" AS "a"
SET "Status" = @p,
    "AttemptId" = NULL
WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Status" = 2;
UPDATE "MediaAcquisition" AS "m"
SET "Reserved" = @p
WHERE "m"."WorkspaceId" = @workspace AND "m"."AccountId" = @account AND "m"."Reserved" > 0;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
-- Executed 2 times
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
SELECT EXISTS (
    SELECT 1
    FROM "ArchiveJob" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Kind" = @kind AND "a"."Target" = @target);
SELECT "a"."Id", "a"."Identity", "a"."LastId", "a"."MediaInitialized"
FROM "ArchiveStore" AS "a"
WHERE "a"."Id" = 1
LIMIT 2;
UPDATE "AccountControl" SET "PolicyRevision" = @p0, "Revision" = @p1
WHERE "AccountId" = @p2 AND "WorkspaceId" = @p3
RETURNING 1;
INSERT INTO "ArchiveJob" ("AccountId", "Id", "WorkspaceId", "AttemptId", "Condition", "EligibleAt", "Episode", "Failures", "Kind", "MediaId", "PeerId", "Progress", "Status", "Target")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9, @p10, @p11, @p12, @p13);
UPDATE "ArchiveStore" SET "LastId" = @p0
WHERE "Id" = @p1
RETURNING 1;
-- Executed 2 times
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
UPDATE "CapturePolicy" SET "Desired" = @p0
WHERE "AccountId" = @p1 AND "WorkspaceId" = @p2
RETURNING 1;
INSERT INTO "CapturePolicyRevision" ("AccountId", "Revision", "WorkspaceId", "At")
VALUES (@p0, @p1, @p2, @p3);
UPDATE "Peer" SET "Selected" = @p0
WHERE "AccountId" = @p1 AND "Id" = @p2 AND "WorkspaceId" = @p3
RETURNING 1;
INSERT INTO "CaptureSelection" ("AccountId", "PeerId", "Revision", "WorkspaceId", "InheritedFrom", "Selected")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5);
COMMIT;

-- ReadTelegramRegistration
BEGIN;
SELECT "t"."WorkspaceId", "t"."Revision"
FROM "TelegramRegistration" AS "t"
WHERE "t"."WorkspaceId" = @workspace
LIMIT 2;
ROLLBACK;

-- ReadTelegramWorkspaces
BEGIN;
SELECT "t0"."WorkspaceId"
FROM (
    SELECT DISTINCT "t"."WorkspaceId"
    FROM "TelegramAccount" AS "t"
) AS "t0"
ORDER BY "t0"."WorkspaceId";
ROLLBACK;

-- ReadTelegramAccount
BEGIN;
SELECT "t"."WorkspaceId", "t"."AccountId", "t"."ActiveTelegramUserId", "t"."Name", "t"."SortName", "t"."TelegramUserId", "t0"."WorkspaceId", "t0"."AccountId", "t0"."AttemptId", "t0"."Generation", "t0"."Phase", "t0"."Registration", "t0"."Revision", "t0"."UnconfirmedLogin", "t0"."WasPaused"
FROM "TelegramAccount" AS "t"
LEFT JOIN "TelegramSession" AS "t0" ON "t"."WorkspaceId" = "t0"."WorkspaceId" AND "t"."AccountId" = "t0"."AccountId"
WHERE "t"."WorkspaceId" = @workspace AND "t"."AccountId" = @account
LIMIT 2;
ROLLBACK;

-- ReadTelegramSetup
BEGIN;
SELECT "t"."WorkspaceId", "t"."Revision"
FROM "TelegramRegistration" AS "t"
WHERE "t"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "t"."WorkspaceId", "t"."AccountId", "t"."ActiveTelegramUserId", "t"."Name", "t"."SortName", "t"."TelegramUserId", "t0"."WorkspaceId", "t0"."AccountId", "t0"."AttemptId", "t0"."Generation", "t0"."Phase", "t0"."Registration", "t0"."Revision", "t0"."UnconfirmedLogin", "t0"."WasPaused"
FROM "TelegramAccount" AS "t"
LEFT JOIN "TelegramSession" AS "t0" ON "t"."WorkspaceId" = "t0"."WorkspaceId" AND "t"."AccountId" = "t0"."AccountId"
WHERE "t"."WorkspaceId" = @workspace
ORDER BY "t"."AccountId";
ROLLBACK;

-- IsTelegramSessionCurrent
BEGIN;
SELECT "t"."WorkspaceId", "t"."AccountId", "t"."ActiveTelegramUserId", "t"."Name", "t"."SortName", "t"."TelegramUserId", "t0"."WorkspaceId", "t0"."AccountId", "t0"."AttemptId", "t0"."Generation", "t0"."Phase", "t0"."Registration", "t0"."Revision", "t0"."UnconfirmedLogin", "t0"."WasPaused"
FROM "TelegramAccount" AS "t"
LEFT JOIN "TelegramSession" AS "t0" ON "t"."WorkspaceId" = "t0"."WorkspaceId" AND "t"."AccountId" = "t0"."AccountId"
WHERE "t"."WorkspaceId" = @workspace AND "t"."AccountId" = @account
LIMIT 2;
SELECT "t"."WorkspaceId", "t"."Revision"
FROM "TelegramRegistration" AS "t"
WHERE "t"."WorkspaceId" = @workspace
LIMIT 2;
ROLLBACK;

-- ReadTelegramCatalog
BEGIN;
SELECT "c"."WorkspaceId", "c"."AccountId", "c"."Applied", "c"."Desired"
FROM "CapturePolicy" AS "c"
WHERE "c"."WorkspaceId" = @workspace AND "c"."AccountId" = @account
LIMIT 2;
SELECT "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId"
FROM "Peer" AS "p"
WHERE "p"."WorkspaceId" = @workspace AND "p"."AccountId" = @account AND "p"."Id" > @start AND instr("p"."SortName", @term) > 0
ORDER BY "p"."Id"
LIMIT @p;
ROLLBACK;

-- ReadTelegramLivePlan
BEGIN;
SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Generation", "a"."Paused", "a"."PolicyRevision", "a"."Revision", "a"."SourceEnabled", "c"."WorkspaceId", "c"."AccountId", "c"."Applied", "c"."Desired"
FROM "TelegramAccount" AS "t"
LEFT JOIN "AccountControl" AS "a" ON "t"."WorkspaceId" = "a"."WorkspaceId" AND "t"."AccountId" = "a"."AccountId"
LEFT JOIN "CapturePolicy" AS "c" ON "t"."WorkspaceId" = "c"."WorkspaceId" AND "t"."AccountId" = "c"."AccountId"
WHERE "t"."WorkspaceId" = @workspace AND "t"."AccountId" = @account AND "a"."SourceEnabled" AND NOT ("a"."Paused")
LIMIT 2;
SELECT "p"."Kind", "p"."SourceId"
FROM "Peer" AS "p"
WHERE "p"."WorkspaceId" = @workspace AND "p"."AccountId" = @account AND "p"."Selected"
ORDER BY "p"."SourceId";
ROLLBACK;

-- TryApplyTelegramPolicy
BEGIN IMMEDIATE;
SELECT EXISTS (
    SELECT 1
    FROM "AccountControl" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Generation" = @generation AND "a"."Revision" = @control AND "a"."PolicyRevision" = @policy AND "a"."SourceEnabled" AND NOT ("a"."Paused"));
SELECT "c"."WorkspaceId", "c"."AccountId", "c"."Applied", "c"."Desired"
FROM "CapturePolicy" AS "c"
WHERE "c"."WorkspaceId" = @workspace AND "c"."AccountId" = @account
LIMIT 2;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
UPDATE "CapturePolicy" SET "Applied" = @p0
WHERE "AccountId" = @p1 AND "WorkspaceId" = @p2
RETURNING 1;
COMMIT;

-- CommitLive
BEGIN IMMEDIATE;
SELECT EXISTS (
    SELECT 1
    FROM "AccountControl" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Generation" = @generation AND "a"."Revision" = @control AND "a"."PolicyRevision" = @policy AND "a"."SourceEnabled" AND NOT ("a"."Paused"));
SELECT "c"."WorkspaceId", "c"."AccountId", "c"."Id", "c"."ControlRevision", "c"."Delivery", "c"."Generation", "c"."ObservedAt", "c"."Origin", "c"."PolicyRevision", "c"."Receipt"
FROM "CaptureBatch" AS "c"
WHERE "c"."WorkspaceId" = @workspace AND "c"."AccountId" = @account AND "c"."Delivery" = @delivery
LIMIT 2;
SELECT "s"."WorkspaceId", "s"."AccountId", "s"."Connection", "s"."Generation", "s"."Position", "s"."ProtectedPeers", "s"."Receipt"
FROM "SourceCheckpoint" AS "s"
WHERE "s"."WorkspaceId" = @workspace AND "s"."AccountId" = @account
LIMIT 2;
SELECT "a"."Id", "a"."Identity", "a"."LastId", "a"."MediaInitialized"
FROM "ArchiveStore" AS "a"
WHERE "a"."Id" = 1
LIMIT 2;
SELECT "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId"
FROM "Peer" AS "p"
WHERE "p"."WorkspaceId" = @workspace AND "p"."AccountId" = @account AND "p"."Selected" AND "p"."SourceId" = @peerIds1;
SELECT "m"."WorkspaceId", "m"."AccountId", "m"."Id", "m"."PeerId", "m"."SourceId", "c"."WorkspaceId", "c"."AccountId", "c"."MessageId", "c"."ObservationId", "c"."PeerId", "c"."SentAt", "c"."SourceId", "m0"."WorkspaceId", "m0"."AccountId", "m0"."Id", "m0"."BatchId", "m0"."Body", "m0"."Deleted", "m0"."Disposition", "m0"."EditedAt", "m0"."MessageId", "m0"."Ordinal", "m0"."Outgoing", "m0"."Pts", "m0"."ReplyTo", "m0"."SenderDisplay", "m0"."SenderId", "m0"."SenderKind", "m0"."SentAt", "m0"."SourceIdentity", "m0"."StreamId", "m0"."StreamKind"
FROM "Message" AS "m"
LEFT JOIN "CurrentConversation" AS "c" ON "m"."WorkspaceId" = "c"."WorkspaceId" AND "m"."AccountId" = "c"."AccountId" AND "m"."Id" = "c"."MessageId"
LEFT JOIN "MessageObservationRow" AS "m0" ON "c"."WorkspaceId" = "m0"."WorkspaceId" AND "c"."AccountId" = "m0"."AccountId" AND "c"."ObservationId" = "m0"."Id"
WHERE "m"."WorkspaceId" = @workspace AND "m"."AccountId" = @account AND "m"."PeerId" = @chatIds1 AND "m"."SourceId" = @sourceIds1;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
UPDATE "ArchiveStore" SET "LastId" = @p0
WHERE "Id" = @p1
RETURNING 1;
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
INSERT INTO "CaptureBatch" ("AccountId", "Id", "WorkspaceId", "ControlRevision", "Delivery", "Generation", "ObservedAt", "Origin", "PolicyRevision", "Receipt")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9);
INSERT INTO "Message" ("AccountId", "Id", "WorkspaceId", "PeerId", "SourceId")
VALUES (@p0, @p1, @p2, @p3, @p4);
INSERT INTO "SourceCheckpoint" ("AccountId", "WorkspaceId", "Connection", "Generation", "Position", "ProtectedPeers", "Receipt")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6);
INSERT INTO "CaptureInputRow" ("AccountId", "BatchId", "Ordinal", "WorkspaceId", "Outcome", "PeerKind", "ProtectedEvidence", "RepeatedObservationId", "SourceMessageId", "SourcePeerId")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9);
INSERT INTO "MessageObservationRow" ("AccountId", "Id", "WorkspaceId", "BatchId", "Body", "Deleted", "Disposition", "EditedAt", "MessageId", "Ordinal", "Outgoing", "Pts", "ReplyTo", "SenderDisplay", "SenderId", "SenderKind", "SentAt", "SourceIdentity", "StreamId", "StreamKind")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9, @p10, @p11, @p12, @p13, @p14, @p15, @p16, @p17, @p18, @p19);
INSERT INTO "CurrentConversation" ("AccountId", "MessageId", "WorkspaceId", "ObservationId", "PeerId", "SentAt", "SourceId")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6);
INSERT INTO "MediaRevision" ("AccountId", "Id", "WorkspaceId", "FileName", "Kind", "Length", "Mime", "ObservationId", "Position", "ProtectedLocator", "ProtectedMetadata", "SourceId")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9, @p10, @p11);
INSERT INTO "SearchDocument" ("Id", "AccountId", "Body", "Deleted", "MessageId", "ObservationId", "PeerId", "SentAt", "SourceId", "WorkspaceId")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9);
INSERT INTO "ArchiveJob" ("AccountId", "Id", "WorkspaceId", "AttemptId", "Condition", "EligibleAt", "Episode", "Failures", "Kind", "MediaId", "PeerId", "Progress", "Status", "Target")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9, @p10, @p11, @p12, @p13);
COMMIT;

-- CommitLiveReplay
BEGIN IMMEDIATE;
SELECT EXISTS (
    SELECT 1
    FROM "AccountControl" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Generation" = @generation AND "a"."Revision" = @control AND "a"."PolicyRevision" = @policy AND "a"."SourceEnabled" AND NOT ("a"."Paused"));
SELECT "c"."WorkspaceId", "c"."AccountId", "c"."Id", "c"."ControlRevision", "c"."Delivery", "c"."Generation", "c"."ObservedAt", "c"."Origin", "c"."PolicyRevision", "c"."Receipt"
FROM "CaptureBatch" AS "c"
WHERE "c"."WorkspaceId" = @workspace AND "c"."AccountId" = @account AND "c"."Delivery" = @delivery
LIMIT 2;
COMMIT;

-- ReadLiveResume
BEGIN;
SELECT "s"."WorkspaceId", "s"."AccountId", "s"."Connection", "s"."Generation", "s"."Position", "s"."ProtectedPeers", "s"."Receipt"
FROM "SourceCheckpoint" AS "s"
WHERE "s"."WorkspaceId" = @workspace AND "s"."AccountId" = @account
LIMIT 2;
ROLLBACK;

-- ReadTelegramCaptureHealth
BEGIN;
SELECT "s"."Connection", EXISTS (
    SELECT 1
    FROM "Peer" AS "p"
    WHERE "p"."WorkspaceId" = @workspace2 AND "p"."AccountId" = @account3 AND "p"."Selected") AS "Selected", EXISTS (
    SELECT 1
    FROM "CoverageInterval" AS "c"
    WHERE "c"."WorkspaceId" = @workspace4 AND "c"."AccountId" = @account5 AND "c"."Reason" <> 1) AS "Gap"
FROM "SourceCheckpoint" AS "s"
WHERE "s"."WorkspaceId" = @workspace AND "s"."AccountId" = @account
LIMIT 2;
ROLLBACK;

-- MarkTelegramCaptureInterrupted
BEGIN IMMEDIATE;
SELECT EXISTS (
    SELECT 1
    FROM "AccountControl" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Generation" = @generation AND "a"."Revision" = @control AND "a"."PolicyRevision" = @policy AND "a"."SourceEnabled" AND NOT ("a"."Paused"));
SELECT "s"."WorkspaceId", "s"."AccountId", "s"."Connection", "s"."Generation", "s"."Position", "s"."ProtectedPeers", "s"."Receipt"
FROM "SourceCheckpoint" AS "s"
WHERE "s"."WorkspaceId" = @workspace AND "s"."AccountId" = @account
LIMIT 2;
SELECT "a"."Id", "a"."Identity", "a"."LastId", "a"."MediaInitialized"
FROM "ArchiveStore" AS "a"
WHERE "a"."Id" = 1
LIMIT 2;
SELECT "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId"
FROM "Peer" AS "p"
WHERE "p"."WorkspaceId" = @workspace AND "p"."AccountId" = @account AND "p"."Selected" AND NOT EXISTS (
    SELECT 1
    FROM "ArchiveJob" AS "a"
    WHERE "a"."WorkspaceId" = @workspace2 AND "a"."AccountId" = @account3 AND "a"."PeerId" = "p"."Id" AND "a"."Kind" = 2 AND "a"."Status" <= 5);
SELECT EXISTS (
    SELECT 1
    FROM "ArchiveJob" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Kind" = @kind AND "a"."Target" = @target);
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
INSERT INTO "ArchiveJob" ("AccountId", "Id", "WorkspaceId", "AttemptId", "Condition", "EligibleAt", "Episode", "Failures", "Kind", "MediaId", "PeerId", "Progress", "Status", "Target")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9, @p10, @p11, @p12, @p13);
UPDATE "ArchiveStore" SET "LastId" = @p0
WHERE "Id" = @p1
RETURNING 1;
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
INSERT INTO "CoverageInterval" ("AccountId", "Id", "WorkspaceId", "At", "BatchId", "Reason")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5);
UPDATE "SourceCheckpoint" SET "Connection" = @p0
WHERE "AccountId" = @p1 AND "WorkspaceId" = @p2
RETURNING 1;
COMMIT;

-- ScheduleTelegramReconciliation
BEGIN IMMEDIATE;
SELECT EXISTS (
    SELECT 1
    FROM "AccountControl" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Generation" = @generation AND "a"."Revision" = @control AND "a"."PolicyRevision" = @policy AND "a"."SourceEnabled" AND NOT ("a"."Paused"));
SELECT "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId"
FROM "Peer" AS "p"
WHERE "p"."WorkspaceId" = @workspace AND "p"."AccountId" = @account AND "p"."Selected" AND NOT EXISTS (
    SELECT 1
    FROM "ArchiveJob" AS "a"
    WHERE "a"."WorkspaceId" = @workspace2 AND "a"."AccountId" = @account3 AND "a"."PeerId" = "p"."Id" AND "a"."Kind" = 2 AND "a"."Status" <= 5);
COMMIT;

-- ReadWorkspaceAccess
BEGIN;
SELECT "w"."WorkspaceId", "w"."UserId", "w"."Active", "w"."Revision", "w"."Role"
FROM "WorkspaceMembership" AS "w"
WHERE "w"."WorkspaceId" = @workspace AND "w"."UserId" = @user AND "w"."Active"
LIMIT 2;
SELECT "t"."AccountId"
FROM "TelegramAccountGrant" AS "t"
WHERE "t"."WorkspaceId" = @workspace AND "t"."UserId" = @user;
ROLLBACK;

-- ReadReaderAccounts
BEGIN;
SELECT "t"."AccountId", "t"."Name"
FROM "TelegramAccount" AS "t"
WHERE "t"."WorkspaceId" = @workspace AND EXISTS (
    SELECT 1
    FROM "TelegramAccountGrant" AS "t0"
    WHERE "t0"."WorkspaceId" = @workspace1 AND "t0"."UserId" = 1 AND "t0"."AccountId" = "t"."AccountId")
ORDER BY "t"."SortName", "t"."AccountId";
ROLLBACK;

-- ReadReaderRoster
BEGIN;
SELECT "t"."WorkspaceId", "t"."AccountId", "t"."ActiveTelegramUserId", "t"."Name", "t"."SortName", "t"."TelegramUserId"
FROM "TelegramAccount" AS "t"
WHERE "t"."WorkspaceId" = @workspace AND "t"."AccountId" = @account
LIMIT 2;
SELECT "c"."WorkspaceId", "c"."AccountId", "c"."Applied", "c"."Desired"
FROM "CapturePolicy" AS "c"
WHERE "c"."WorkspaceId" = @workspace AND "c"."AccountId" = @account
LIMIT 2;
SELECT "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId", (
    SELECT CASE
        WHEN "m"."Deleted" THEN 'Deleted in Telegram'
        ELSE "m"."Body"
    END
    FROM "CurrentConversation" AS "c1"
    INNER JOIN "MessageObservationRow" AS "m" ON "c1"."WorkspaceId" = "m"."WorkspaceId" AND "c1"."AccountId" = "m"."AccountId" AND "c1"."ObservationId" = "m"."Id"
    WHERE "c1"."WorkspaceId" = @workspace2 AND "c1"."AccountId" = @account3 AND "c1"."PeerId" = "p"."Id"
    ORDER BY "c1"."SourceId" DESC
    LIMIT 1) AS "Preview", (
    SELECT MAX("c2"."SentAt")
    FROM "CurrentConversation" AS "c2"
    WHERE "c2"."WorkspaceId" = @workspace2 AND "c2"."AccountId" = @account3 AND "c2"."PeerId" = "p"."Id") AS "Time"
FROM "Peer" AS "p"
WHERE "p"."WorkspaceId" = @workspace AND "p"."AccountId" = @account AND ("p"."Selected" OR EXISTS (
    SELECT 1
    FROM "CurrentConversation" AS "c"
    WHERE "c"."WorkspaceId" = @workspace2 AND "c"."AccountId" = @account3 AND "c"."PeerId" = "p"."Id"))
ORDER BY COALESCE((
    SELECT MAX("c0"."SentAt")
    FROM "CurrentConversation" AS "c0"
    WHERE "c0"."WorkspaceId" = @workspace2 AND "c0"."AccountId" = @account3 AND "c0"."PeerId" = "p"."Id"), 0) DESC, "p"."Id" DESC
LIMIT @p;
ROLLBACK;

-- ReadReaderSnapshot
BEGIN;
SELECT "s"."WorkspaceId", "s"."AccountId", "s"."Id", "s"."Kind", "s"."Name", "s"."SearchId", "s"."Selected", "s"."SortName", "s"."SourceId", "s"."Name0" AS "Name", "c0"."Desired", "c0"."Applied"
FROM (
    SELECT "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId", "t1"."WorkspaceId" AS "WorkspaceId0", "t1"."AccountId" AS "AccountId0", "t1"."Name" AS "Name0"
    FROM "Peer" AS "p"
    INNER JOIN (
        SELECT "t"."WorkspaceId", "t"."AccountId", "t"."Name"
        FROM "TelegramAccount" AS "t"
        WHERE "t"."WorkspaceId" = @workspace2 AND EXISTS (
            SELECT 1
            FROM "TelegramAccountGrant" AS "t0"
            WHERE "t0"."WorkspaceId" = @workspace3 AND "t0"."UserId" = 1 AND "t0"."AccountId" = "t"."AccountId")
    ) AS "t1" ON "p"."AccountId" = "t1"."AccountId"
    WHERE "p"."WorkspaceId" = @workspace AND ("p"."Selected" OR EXISTS (
        SELECT 1
        FROM "CurrentConversation" AS "c"
        WHERE "c"."WorkspaceId" = @workspace1 AND "c"."AccountId" = "p"."AccountId" AND "c"."PeerId" = "p"."Id"))
    ORDER BY "p"."SortName", "p"."AccountId", "p"."Id"
    LIMIT @p
) AS "s"
LEFT JOIN "CapturePolicy" AS "c0" ON "s"."WorkspaceId0" = "c0"."WorkspaceId" AND "s"."AccountId0" = "c0"."AccountId"
ORDER BY "s"."SortName", "s"."AccountId", "s"."Id";
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId", "t0"."Name", "c"."Desired", "c"."Applied"
FROM "Peer" AS "p"
INNER JOIN (
    SELECT "t"."WorkspaceId", "t"."AccountId", "t"."Name"
    FROM "TelegramAccount" AS "t"
    WHERE "t"."WorkspaceId" = @workspace2 AND "t"."AccountId" = @account3
) AS "t0" ON "p"."AccountId" = "t0"."AccountId"
LEFT JOIN "CapturePolicy" AS "c" ON "t0"."WorkspaceId" = "c"."WorkspaceId" AND "t0"."AccountId" = "c"."AccountId"
WHERE "p"."WorkspaceId" = @workspace AND "p"."AccountId" = @account AND "p"."Id" = @id
LIMIT 2;
SELECT "c"."WorkspaceId", "c"."AccountId", "c"."PredecessorId", "c"."Evidence", "c"."ObservedAt", "c"."State", "c"."SuccessorId", "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId", "p0"."WorkspaceId", "p0"."AccountId", "p0"."Id", "p0"."Kind", "p0"."Name", "p0"."SearchId", "p0"."Selected", "p0"."SortName", "p0"."SourceId"
FROM "ChatMigration" AS "c"
INNER JOIN "Peer" AS "p" ON "c"."WorkspaceId" = "p"."WorkspaceId" AND "c"."AccountId" = "p"."AccountId" AND "c"."PredecessorId" = "p"."Id"
LEFT JOIN "Peer" AS "p0" ON "c"."WorkspaceId" = "p0"."WorkspaceId" AND "c"."AccountId" = "p0"."AccountId" AND "c"."SuccessorId" = "p0"."Id"
WHERE "c"."WorkspaceId" = @workspace AND "c"."AccountId" = @account AND ("c"."PredecessorId" = @id OR "c"."SuccessorId" = @id3)
ORDER BY "c"."SuccessorId" IS NULL, "c"."ObservedAt"
LIMIT 1;
SELECT "c0"."PeerId", "c0"."ObservationId", "m"."Body", "m"."Deleted"
FROM (
    SELECT "c"."WorkspaceId", "c"."AccountId", "c"."ObservationId", "c"."PeerId", "c"."SourceId", "c"."PeerId" <> @route_First AS "c"
    FROM "CurrentConversation" AS "c"
    WHERE "c"."WorkspaceId" = @workspace AND "c"."AccountId" = @account AND "c"."PeerId" = @route_Chat
    ORDER BY "c"."PeerId" <> @route_First DESC, "c"."SourceId" DESC
    LIMIT @p
) AS "c0"
INNER JOIN "MessageObservationRow" AS "m" ON "c0"."WorkspaceId" = "m"."WorkspaceId" AND "c0"."AccountId" = "m"."AccountId" AND "c0"."ObservationId" = "m"."Id"
ORDER BY "c0"."c" DESC, "c0"."SourceId" DESC;
ROLLBACK;

-- ReadReaderTimeline
BEGIN;
SELECT "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId", "t0"."Name", "c"."Desired", "c"."Applied"
FROM "Peer" AS "p"
INNER JOIN (
    SELECT "t"."WorkspaceId", "t"."AccountId", "t"."Name"
    FROM "TelegramAccount" AS "t"
    WHERE "t"."WorkspaceId" = @workspace2 AND "t"."AccountId" = @account3
) AS "t0" ON "p"."AccountId" = "t0"."AccountId"
LEFT JOIN "CapturePolicy" AS "c" ON "t0"."WorkspaceId" = "c"."WorkspaceId" AND "t0"."AccountId" = "c"."AccountId"
WHERE "p"."WorkspaceId" = @workspace AND "p"."AccountId" = @account AND "p"."Id" = @id
LIMIT 2;
SELECT "c"."WorkspaceId", "c"."AccountId", "c"."PredecessorId", "c"."Evidence", "c"."ObservedAt", "c"."State", "c"."SuccessorId", "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId", "p0"."WorkspaceId", "p0"."AccountId", "p0"."Id", "p0"."Kind", "p0"."Name", "p0"."SearchId", "p0"."Selected", "p0"."SortName", "p0"."SourceId"
FROM "ChatMigration" AS "c"
INNER JOIN "Peer" AS "p" ON "c"."WorkspaceId" = "p"."WorkspaceId" AND "c"."AccountId" = "p"."AccountId" AND "c"."PredecessorId" = "p"."Id"
LEFT JOIN "Peer" AS "p0" ON "c"."WorkspaceId" = "p0"."WorkspaceId" AND "c"."AccountId" = "p0"."AccountId" AND "c"."SuccessorId" = "p0"."Id"
WHERE "c"."WorkspaceId" = @workspace AND "c"."AccountId" = @account AND ("c"."PredecessorId" = @id OR "c"."SuccessorId" = @id3)
ORDER BY "c"."SuccessorId" IS NULL, "c"."ObservedAt"
LIMIT 1;
SELECT "c0"."PeerId", "c0"."SourceId", "c0"."ObservationId", "c0"."SentAt", "m"."Body", "m"."EditedAt", "c1"."ObservedAt", "m"."SenderDisplay", "m"."Outgoing", "m"."ReplyTo", "m"."Deleted", (
    SELECT COUNT(*)
    FROM "MessageObservationRow" AS "m0"
    WHERE "m0"."WorkspaceId" = @workspace6 AND "m0"."AccountId" = @account7 AND "m0"."MessageId" = "c0"."MessageId") AS "Versions", CASE
    WHEN "m"."Deleted" THEN (
        SELECT "m1"."SenderDisplay"
        FROM "MessageObservationRow" AS "m1"
        WHERE "m1"."WorkspaceId" = @workspace6 AND "m1"."AccountId" = @account7 AND "m1"."MessageId" = "c0"."MessageId" AND "m1"."Id" < "c0"."ObservationId" AND NOT ("m1"."Deleted") AND "m1"."Disposition" = 1
        ORDER BY "m1"."Id" DESC
        LIMIT 1)
END AS "PriorSender", CASE
    WHEN "m"."Deleted" THEN (
        SELECT "m2"."Outgoing"
        FROM "MessageObservationRow" AS "m2"
        WHERE "m2"."WorkspaceId" = @workspace6 AND "m2"."AccountId" = @account7 AND "m2"."MessageId" = "c0"."MessageId" AND "m2"."Id" < "c0"."ObservationId" AND NOT ("m2"."Deleted") AND "m2"."Disposition" = 1
        ORDER BY "m2"."Id" DESC
        LIMIT 1)
END AS "PriorOutgoing"
FROM (
    SELECT "c"."WorkspaceId", "c"."AccountId", "c"."MessageId", "c"."ObservationId", "c"."PeerId", "c"."SentAt", "c"."SourceId", "c"."PeerId" <> @route_First AS "c"
    FROM "CurrentConversation" AS "c"
    WHERE "c"."WorkspaceId" = @workspace AND "c"."AccountId" = @account AND "c"."PeerId" = @route_Chat
    ORDER BY "c"."PeerId" <> @route_First DESC, "c"."SourceId" DESC
    LIMIT @p
) AS "c0"
INNER JOIN "MessageObservationRow" AS "m" ON "c0"."WorkspaceId" = "m"."WorkspaceId" AND "c0"."AccountId" = "m"."AccountId" AND "c0"."ObservationId" = "m"."Id"
INNER JOIN "CaptureBatch" AS "c1" ON "m"."WorkspaceId" = "c1"."WorkspaceId" AND "m"."AccountId" = "c1"."AccountId" AND "m"."BatchId" = "c1"."Id"
ORDER BY "c0"."c" DESC, "c0"."SourceId" DESC;
SELECT "c"."PeerId", "c"."SourceId"
FROM "CurrentConversation" AS "c"
WHERE "c"."WorkspaceId" = @workspace AND "c"."AccountId" = @account AND "c"."PeerId" = @route_Chat
ORDER BY "c"."PeerId" <> @route_First DESC, "c"."SourceId" DESC
LIMIT @p;
SELECT EXISTS (
    SELECT 1
    FROM "CurrentConversation" AS "c"
    WHERE "c"."WorkspaceId" = @workspace AND "c"."AccountId" = @account AND "c"."PeerId" = @route_Chat AND "c"."PeerId" = @key_Chat AND "c"."SourceId" < @key_Message);
SELECT "m"."Id", "m"."ObservationId", "m"."Position", "m"."FileName", "m"."ProtectedLocator" IS NOT NULL AS "HasLocator", "m2"."WorkspaceId" IS NOT NULL AND "m2"."AccountId" IS NOT NULL AND "m2"."MediaId" IS NOT NULL AND "m2"."Damaged" AS "Damaged", "m2"."Phase", "m2"."Preview", "a2"."Status", "p0"."Selected", "a0"."Paused", "a0"."SourceEnabled"
FROM "MediaRevision" AS "m"
INNER JOIN "MessageObservationRow" AS "m0" ON "m"."WorkspaceId" = "m0"."WorkspaceId" AND "m"."AccountId" = "m0"."AccountId" AND "m"."ObservationId" = "m0"."Id"
INNER JOIN "Message" AS "m1" ON "m0"."WorkspaceId" = "m1"."WorkspaceId" AND "m0"."AccountId" = "m1"."AccountId" AND "m0"."MessageId" = "m1"."Id"
INNER JOIN (
    SELECT "p"."Id", "p"."Selected"
    FROM "Peer" AS "p"
    WHERE "p"."WorkspaceId" = @workspace3 AND "p"."AccountId" = @account4
) AS "p0" ON "m1"."PeerId" = "p0"."Id"
INNER JOIN (
    SELECT "a"."AccountId", "a"."Paused", "a"."SourceEnabled"
    FROM "AccountControl" AS "a"
    WHERE "a"."WorkspaceId" = @workspace5 AND "a"."AccountId" = @account6
) AS "a0" ON "m"."AccountId" = "a0"."AccountId"
LEFT JOIN (
    SELECT "a1"."MediaId", "a1"."Status"
    FROM "ArchiveJob" AS "a1"
    WHERE "a1"."WorkspaceId" = @workspace7 AND "a1"."AccountId" = @account8 AND "a1"."Kind" = 3
) AS "a2" ON "m"."Id" = "a2"."MediaId"
LEFT JOIN "MediaAcquisition" AS "m2" ON "m"."WorkspaceId" = "m2"."WorkspaceId" AND "m"."AccountId" = "m2"."AccountId" AND "m"."Id" = "m2"."MediaId"
WHERE "m"."WorkspaceId" = @workspace AND "m"."AccountId" = @account AND "m"."ObservationId" IN (@observations1, @observations2, @observations3, @observations4, @observations5, @observations6, @observations7, @observations8, @observations9, @observations10, @observations11, @observations12, @observations13, @observations14, @observations15, @observations16, @observations17, @observations18, @observations19, @observations20, @observations21, @observations22, @observations23, @observations24, @observations25, @observations26, @observations27, @observations28, @observations29, @observations30, @observations31, @observations32, @observations33, @observations34, @observations35, @observations36, @observations37, @observations38, @observations39, @observations40, @observations41, @observations42, @observations43, @observations44, @observations45, @observations46, @observations47, @observations48, @observations49, @observations50) AND "m"."Position" < 256
ORDER BY "m"."ObservationId", "m"."Position";
ROLLBACK;

-- ReadReaderHistory
BEGIN;
SELECT "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId", "t0"."Name", "c"."Desired", "c"."Applied"
FROM "Peer" AS "p"
INNER JOIN (
    SELECT "t"."WorkspaceId", "t"."AccountId", "t"."Name"
    FROM "TelegramAccount" AS "t"
    WHERE "t"."WorkspaceId" = @workspace2 AND "t"."AccountId" = @account3
) AS "t0" ON "p"."AccountId" = "t0"."AccountId"
LEFT JOIN "CapturePolicy" AS "c" ON "t0"."WorkspaceId" = "c"."WorkspaceId" AND "t0"."AccountId" = "c"."AccountId"
WHERE "p"."WorkspaceId" = @workspace AND "p"."AccountId" = @account AND "p"."Id" = @id
LIMIT 2;
SELECT "s"."Id", "s"."Body", "s"."SentAt", "s"."EditedAt", "c"."ObservedAt", "s"."SenderDisplay", "c"."Origin", "s"."Disposition", "s"."Deleted"
FROM (
    SELECT "m"."WorkspaceId", "m"."AccountId", "m"."Id", "m"."BatchId", "m"."Body", "m"."Deleted", "m"."Disposition", "m"."EditedAt", "m"."SenderDisplay", "m"."SentAt"
    FROM "MessageObservationRow" AS "m"
    INNER JOIN "Message" AS "m0" ON "m"."WorkspaceId" = "m0"."WorkspaceId" AND "m"."AccountId" = "m0"."AccountId" AND "m"."MessageId" = "m0"."Id"
    WHERE "m"."WorkspaceId" = @workspace AND "m"."AccountId" = @account AND "m0"."PeerId" = @chat AND "m0"."SourceId" = @source AND "m"."Id" > @start
    ORDER BY "m"."Id"
    LIMIT @p
) AS "s"
INNER JOIN "CaptureBatch" AS "c" ON "s"."WorkspaceId" = "c"."WorkspaceId" AND "s"."AccountId" = "c"."AccountId" AND "s"."BatchId" = "c"."Id"
ORDER BY "s"."Id";
SELECT "m"."Id", "m"."ObservationId", "m"."Position", "m"."FileName", "m"."ProtectedLocator" IS NOT NULL AS "HasLocator", "m2"."WorkspaceId" IS NOT NULL AND "m2"."AccountId" IS NOT NULL AND "m2"."MediaId" IS NOT NULL AND "m2"."Damaged" AS "Damaged", "m2"."Phase", "m2"."Preview", "a2"."Status", "p0"."Selected", "a0"."Paused", "a0"."SourceEnabled"
FROM "MediaRevision" AS "m"
INNER JOIN "MessageObservationRow" AS "m0" ON "m"."WorkspaceId" = "m0"."WorkspaceId" AND "m"."AccountId" = "m0"."AccountId" AND "m"."ObservationId" = "m0"."Id"
INNER JOIN "Message" AS "m1" ON "m0"."WorkspaceId" = "m1"."WorkspaceId" AND "m0"."AccountId" = "m1"."AccountId" AND "m0"."MessageId" = "m1"."Id"
INNER JOIN (
    SELECT "p"."Id", "p"."Selected"
    FROM "Peer" AS "p"
    WHERE "p"."WorkspaceId" = @workspace3 AND "p"."AccountId" = @account4
) AS "p0" ON "m1"."PeerId" = "p0"."Id"
INNER JOIN (
    SELECT "a"."AccountId", "a"."Paused", "a"."SourceEnabled"
    FROM "AccountControl" AS "a"
    WHERE "a"."WorkspaceId" = @workspace5 AND "a"."AccountId" = @account6
) AS "a0" ON "m"."AccountId" = "a0"."AccountId"
LEFT JOIN (
    SELECT "a1"."MediaId", "a1"."Status"
    FROM "ArchiveJob" AS "a1"
    WHERE "a1"."WorkspaceId" = @workspace7 AND "a1"."AccountId" = @account8 AND "a1"."Kind" = 3
) AS "a2" ON "m"."Id" = "a2"."MediaId"
LEFT JOIN "MediaAcquisition" AS "m2" ON "m"."WorkspaceId" = "m2"."WorkspaceId" AND "m"."AccountId" = "m2"."AccountId" AND "m"."Id" = "m2"."MediaId"
WHERE "m"."WorkspaceId" = @workspace AND "m"."AccountId" = @account AND "m"."ObservationId" = @observations1 AND "m"."Position" < 256
ORDER BY "m"."ObservationId", "m"."Position";
ROLLBACK;

-- ReadRetainedObservation
BEGIN;
SELECT "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId", "t0"."Name", "c"."Desired", "c"."Applied"
FROM "Peer" AS "p"
INNER JOIN (
    SELECT "t"."WorkspaceId", "t"."AccountId", "t"."Name"
    FROM "TelegramAccount" AS "t"
    WHERE "t"."WorkspaceId" = @workspace2 AND "t"."AccountId" = @account3
) AS "t0" ON "p"."AccountId" = "t0"."AccountId"
LEFT JOIN "CapturePolicy" AS "c" ON "t0"."WorkspaceId" = "c"."WorkspaceId" AND "t0"."AccountId" = "c"."AccountId"
WHERE "p"."WorkspaceId" = @workspace AND "p"."AccountId" = @account AND "p"."Id" = @id
LIMIT 2;
SELECT "s"."ObservationId"
FROM "SearchDocument" AS "s"
WHERE "s"."WorkspaceId" = @workspace AND "s"."AccountId" = @account AND "s"."PeerId" = @_8__locals1_chat AND "s"."SourceId" = @_8__locals1_source AND "s"."Deleted" AND EXISTS (
    SELECT 1
    FROM "MessageObservationRow" AS "m"
    WHERE "m"."WorkspaceId" = @workspace4 AND "m"."AccountId" = @account5 AND "m"."Id" = "s"."ObservationId" AND NOT ("m"."Deleted"))
LIMIT 2;
ROLLBACK;

-- ReadSharedMedia
BEGIN;
SELECT "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId", "t0"."Name", "c"."Desired", "c"."Applied"
FROM "Peer" AS "p"
INNER JOIN (
    SELECT "t"."WorkspaceId", "t"."AccountId", "t"."Name"
    FROM "TelegramAccount" AS "t"
    WHERE "t"."WorkspaceId" = @workspace2 AND "t"."AccountId" = @account3
) AS "t0" ON "p"."AccountId" = "t0"."AccountId"
LEFT JOIN "CapturePolicy" AS "c" ON "t0"."WorkspaceId" = "c"."WorkspaceId" AND "t0"."AccountId" = "c"."AccountId"
WHERE "p"."WorkspaceId" = @workspace AND "p"."AccountId" = @account AND "p"."Id" = @id
LIMIT 2;
SELECT "c"."WorkspaceId", "c"."AccountId", "c"."PredecessorId", "c"."Evidence", "c"."ObservedAt", "c"."State", "c"."SuccessorId", "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId", "p0"."WorkspaceId", "p0"."AccountId", "p0"."Id", "p0"."Kind", "p0"."Name", "p0"."SearchId", "p0"."Selected", "p0"."SortName", "p0"."SourceId"
FROM "ChatMigration" AS "c"
INNER JOIN "Peer" AS "p" ON "c"."WorkspaceId" = "p"."WorkspaceId" AND "c"."AccountId" = "p"."AccountId" AND "c"."PredecessorId" = "p"."Id"
LEFT JOIN "Peer" AS "p0" ON "c"."WorkspaceId" = "p0"."WorkspaceId" AND "c"."AccountId" = "p0"."AccountId" AND "c"."SuccessorId" = "p0"."Id"
WHERE "c"."WorkspaceId" = @workspace AND "c"."AccountId" = @account AND ("c"."PredecessorId" = @id OR "c"."SuccessorId" = @id3)
ORDER BY "c"."SuccessorId" IS NULL, "c"."ObservedAt"
LIMIT 1;
SELECT "c"."PeerId", "c"."SourceId", "c"."ObservationId"
FROM "CurrentConversation" AS "c"
WHERE "c"."WorkspaceId" = @workspace AND "c"."AccountId" = @account AND "c"."PeerId" = @route_Chat AND EXISTS (
    SELECT 1
    FROM "MediaRevision" AS "m"
    WHERE "m"."WorkspaceId" = @workspace4 AND "m"."AccountId" = @account5 AND "m"."ObservationId" = "c"."ObservationId")
ORDER BY "c"."ObservationId" DESC
LIMIT @p;
SELECT "m"."Id", "m"."ObservationId", "m"."Position", "m"."FileName", "m"."ProtectedLocator" IS NOT NULL AS "HasLocator", "m2"."WorkspaceId" IS NOT NULL AND "m2"."AccountId" IS NOT NULL AND "m2"."MediaId" IS NOT NULL AND "m2"."Damaged" AS "Damaged", "m2"."Phase", "m2"."Preview", "a2"."Status", "p0"."Selected", "a0"."Paused", "a0"."SourceEnabled"
FROM "MediaRevision" AS "m"
INNER JOIN "MessageObservationRow" AS "m0" ON "m"."WorkspaceId" = "m0"."WorkspaceId" AND "m"."AccountId" = "m0"."AccountId" AND "m"."ObservationId" = "m0"."Id"
INNER JOIN "Message" AS "m1" ON "m0"."WorkspaceId" = "m1"."WorkspaceId" AND "m0"."AccountId" = "m1"."AccountId" AND "m0"."MessageId" = "m1"."Id"
INNER JOIN (
    SELECT "p"."Id", "p"."Selected"
    FROM "Peer" AS "p"
    WHERE "p"."WorkspaceId" = @workspace3 AND "p"."AccountId" = @account4
) AS "p0" ON "m1"."PeerId" = "p0"."Id"
INNER JOIN (
    SELECT "a"."AccountId", "a"."Paused", "a"."SourceEnabled"
    FROM "AccountControl" AS "a"
    WHERE "a"."WorkspaceId" = @workspace5 AND "a"."AccountId" = @account6
) AS "a0" ON "m"."AccountId" = "a0"."AccountId"
LEFT JOIN (
    SELECT "a1"."MediaId", "a1"."Status"
    FROM "ArchiveJob" AS "a1"
    WHERE "a1"."WorkspaceId" = @workspace7 AND "a1"."AccountId" = @account8 AND "a1"."Kind" = 3
) AS "a2" ON "m"."Id" = "a2"."MediaId"
LEFT JOIN "MediaAcquisition" AS "m2" ON "m"."WorkspaceId" = "m2"."WorkspaceId" AND "m"."AccountId" = "m2"."AccountId" AND "m"."Id" = "m2"."MediaId"
WHERE "m"."WorkspaceId" = @workspace AND "m"."AccountId" = @account AND "m"."ObservationId" = @observations1 AND "m"."Position" < 256
ORDER BY "m"."ObservationId", "m"."Position";
ROLLBACK;

-- SearchReader
BEGIN;
SELECT "t"."WorkspaceId", "t"."AccountId", "t"."ActiveTelegramUserId", "t"."Name", "t"."SortName", "t"."TelegramUserId"
FROM "TelegramAccount" AS "t"
WHERE "t"."WorkspaceId" = @workspace AND "t"."AccountId" = @account
LIMIT 2;
SELECT COUNT(*) FROM SearchDocumentIndex
JOIN SearchDocument AS document ON document.Id = SearchDocumentIndex.rowid
JOIN Peer AS peer ON peer.WorkspaceId = document.WorkspaceId AND peer.AccountId = document.AccountId AND peer.Id = document.PeerId
WHERE SearchDocumentIndex MATCH $term AND document.WorkspaceId = $workspace AND document.AccountId = $account
    AND ($peer IS NULL OR document.PeerId = $peer);
SELECT document.Id, document.PeerId, document.SourceId, document.ObservationId, peer.Name,
    snippet(SearchDocumentIndex, 0, '', '', ' … ', 16), document.SentAt, document.Deleted
FROM SearchDocumentIndex
JOIN SearchDocument AS document ON document.Id = SearchDocumentIndex.rowid
JOIN Peer AS peer ON peer.WorkspaceId = document.WorkspaceId AND peer.AccountId = document.AccountId AND peer.Id = document.PeerId
WHERE SearchDocumentIndex MATCH $term AND document.WorkspaceId = $workspace AND document.AccountId = $account
    AND ($peer IS NULL OR document.PeerId = $peer)
    AND ($after IS NULL OR document.Id < $after)
ORDER BY document.Id DESC LIMIT $limit;
SELECT COUNT(*) FROM PeerNameIndex JOIN Peer AS peer ON peer.SearchId = PeerNameIndex.rowid
WHERE PeerNameIndex MATCH $term AND peer.WorkspaceId = $workspace AND peer.AccountId = $account
    AND ($peer IS NULL OR peer.Id = $peer)
    AND (peer.Selected OR EXISTS (SELECT 1 FROM SearchDocument AS document
        WHERE document.WorkspaceId = peer.WorkspaceId AND document.AccountId = peer.AccountId AND document.PeerId = peer.Id));
SELECT peer.Id, peer.Name FROM PeerNameIndex JOIN Peer AS peer ON peer.SearchId = PeerNameIndex.rowid
WHERE PeerNameIndex MATCH $term AND peer.WorkspaceId = $workspace AND peer.AccountId = $account
    AND ($peer IS NULL OR peer.Id = $peer)
    AND (peer.Selected OR EXISTS (SELECT 1 FROM SearchDocument AS document
        WHERE document.WorkspaceId = peer.WorkspaceId AND document.AccountId = peer.AccountId AND document.PeerId = peer.Id))
    AND ($after IS NULL OR peer.Id > $after)
ORDER BY peer.Id LIMIT $limit;
ROLLBACK;

-- ReadReaderPreferences
BEGIN;
SELECT "r"."WorkspaceId", "r"."UserId", "r"."AccountId", "r"."PeerId", "r"."Revision", "r"."Theme"
FROM "ReaderSettings" AS "r"
WHERE "r"."WorkspaceId" = @workspace AND "r"."UserId" = 1
LIMIT 2;
ROLLBACK;

-- SaveReaderPreferences
BEGIN IMMEDIATE;
SELECT "r"."WorkspaceId", "r"."UserId", "r"."AccountId", "r"."PeerId", "r"."Revision", "r"."Theme"
FROM "ReaderSettings" AS "r"
WHERE "r"."WorkspaceId" = @workspace AND "r"."UserId" = 1
LIMIT 2;
UPDATE "ReaderSettings" SET "Revision" = @p0, "Theme" = @p1
WHERE "UserId" = @p2 AND "WorkspaceId" = @p3
RETURNING 1;
COMMIT;

-- ReadArchiveCursor
BEGIN;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
ROLLBACK;

-- ReadArchiveReplay
BEGIN IMMEDIATE;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
SELECT "b"."WorkspaceId", "b"."Id", "b"."AccountId", "b"."CommittedAt", "b"."Resource"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."Id" > @cursor AND ("b"."AccountId" IS NULL OR EXISTS (
    SELECT 1
    FROM "TelegramAccountGrant" AS "t"
    WHERE "t"."WorkspaceId" = @workspace2 AND "t"."UserId" = 1 AND "t"."AccountId" = "b"."AccountId"))
ORDER BY "b"."Id"
LIMIT @p;
COMMIT;

-- MaintainBrowserReplay
BEGIN IMMEDIATE;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
COMMIT;

-- ReadRuntime
PRAGMA compile_options;
SELECT sqlite_version();
PRAGMA journal_mode;
PRAGMA synchronous;
PRAGMA foreign_keys;
SELECT sqlite_compileoption_used('ENABLE_FTS5');

-- IsMediaStoreInitialized
BEGIN;
SELECT "a"."Id", "a"."Identity", "a"."LastId", "a"."MediaInitialized"
FROM "ArchiveStore" AS "a"
LIMIT 2;
ROLLBACK;

-- MarkMediaStoreInitialized
BEGIN IMMEDIATE;
SELECT "a"."Id", "a"."Identity", "a"."LastId", "a"."MediaInitialized"
FROM "ArchiveStore" AS "a"
LIMIT 2;
COMMIT;

-- TryClaimTelegramHistory
BEGIN IMMEDIATE;
SELECT EXISTS (
    SELECT 1
    FROM "AccountControl" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Generation" = @generation AND "a"."Revision" = @control AND "a"."PolicyRevision" = @policy AND "a"."SourceEnabled" AND NOT ("a"."Paused"));
SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Id", "a"."AttemptId", "a"."Condition", "a"."EligibleAt", "a"."Episode", "a"."Failures", "a"."Kind", "a"."MediaId", "a"."PeerId", "a"."Progress", "a"."Status", "a"."Target", "j0"."WorkspaceId", "j0"."AccountId", "j0"."JobId", "j0"."Id", "j0"."ControlRevision", "j0"."Episode", "j0"."ExpiresAt", "j0"."Generation", "j0"."Owner", "j0"."PolicyRevision", "j0"."Result"
FROM "ArchiveJob" AS "a"
INNER JOIN (
    SELECT "j"."WorkspaceId", "j"."AccountId", "j"."JobId", "j"."Id", "j"."ControlRevision", "j"."Episode", "j"."ExpiresAt", "j"."Generation", "j"."Owner", "j"."PolicyRevision", "j"."Result"
    FROM "JobAttempt" AS "j"
    WHERE "j"."WorkspaceId" = @workspace2 AND "j"."AccountId" = @account3 AND "j"."Result" IS NULL
) AS "j0" ON "a"."Id" = "j0"."JobId" AND "a"."AttemptId" = "j0"."Id"
WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Status" = 2 AND "a"."Kind" <> 1 AND ("j0"."Owner" <> @_owner OR "j0"."Id" <> @liveId OR "j0"."ExpiresAt" <= @now)
ORDER BY "a"."Id"
LIMIT @p;
SELECT "a"."WorkspaceId", "a"."AccountId"
FROM "ArchiveJob" AS "a"
WHERE "a"."Status" = 2
LIMIT @p;
SELECT EXISTS (
    SELECT 1
    FROM "ArchiveJob" AS "a"
    WHERE "a"."Status" = 2 AND "a"."Kind" = 4);
SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Id", "a"."AttemptId", "a"."Condition", "a"."EligibleAt", "a"."Episode", "a"."Failures", "a"."Kind", "a"."MediaId", "a"."PeerId", "a"."Progress", "a"."Status", "a"."Target", "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId", "b"."WorkspaceId", "b"."AccountId", "b"."JobId", "b"."NextBefore", "b"."UpperBound"
FROM "ArchiveJob" AS "a"
INNER JOIN "Peer" AS "p" ON "a"."WorkspaceId" = "p"."WorkspaceId" AND "a"."AccountId" = "p"."AccountId" AND "a"."PeerId" = "p"."Id"
LEFT JOIN "BackfillCursor" AS "b" ON "a"."WorkspaceId" = "b"."WorkspaceId" AND "a"."AccountId" = "b"."AccountId" AND "a"."Id" = "b"."JobId"
WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "p"."Selected" AND "a"."Kind" IN (2, 4) AND ("a"."Status" = 1 OR ("a"."EligibleAt" <= @now AND ("a"."Status" = 3 OR ("a"."Status" = 4 AND "a"."Condition" IN (1, 2, 5)))))
ORDER BY "a"."Id"
LIMIT 1;
SELECT "a"."Id", "a"."Identity", "a"."LastId", "a"."MediaInitialized"
FROM "ArchiveStore" AS "a"
WHERE "a"."Id" = 1
LIMIT 2;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
UPDATE "ArchiveJob" SET "AttemptId" = @p0, "Status" = @p1
WHERE "AccountId" = @p2 AND "Id" = @p3 AND "WorkspaceId" = @p4
RETURNING 1;
UPDATE "ArchiveStore" SET "LastId" = @p0
WHERE "Id" = @p1
RETURNING 1;
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
INSERT INTO "JobAttempt" ("AccountId", "Id", "JobId", "WorkspaceId", "ControlRevision", "Episode", "ExpiresAt", "Generation", "Owner", "PolicyRevision", "Result")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9, @p10);
COMMIT;

-- TryCommitTelegramHistory
BEGIN IMMEDIATE;
SELECT EXISTS (
    SELECT 1
    FROM "AccountControl" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Generation" = @generation AND "a"."Revision" = @control AND "a"."PolicyRevision" = @policy AND "a"."SourceEnabled" AND NOT ("a"."Paused"));
SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Id", "a"."AttemptId", "a"."Condition", "a"."EligibleAt", "a"."Episode", "a"."Failures", "a"."Kind", "a"."MediaId", "a"."PeerId", "a"."Progress", "a"."Status", "a"."Target", "j0"."WorkspaceId", "j0"."AccountId", "j0"."JobId", "j0"."Id", "j0"."ControlRevision", "j0"."Episode", "j0"."ExpiresAt", "j0"."Generation", "j0"."Owner", "j0"."PolicyRevision", "j0"."Result"
FROM "ArchiveJob" AS "a"
INNER JOIN (
    SELECT "j"."WorkspaceId", "j"."AccountId", "j"."JobId", "j"."Id", "j"."ControlRevision", "j"."Episode", "j"."ExpiresAt", "j"."Generation", "j"."Owner", "j"."PolicyRevision", "j"."Result"
    FROM "JobAttempt" AS "j"
    WHERE "j"."WorkspaceId" = @workspace2 AND "j"."AccountId" = @account3
) AS "j0" ON "a"."Id" = "j0"."JobId" AND @token = "j0"."Id"
INNER JOIN "Peer" AS "p" ON "a"."WorkspaceId" = "p"."WorkspaceId" AND "a"."AccountId" = "p"."AccountId" AND "a"."PeerId" = "p"."Id"
WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Id" = @id AND "a"."Status" = 2 AND "a"."AttemptId" = @token6 AND "p"."Selected" AND "j0"."Result" IS NULL AND "j0"."Episode" = "a"."Episode" AND "j0"."Owner" = @_owner AND "j0"."ExpiresAt" > @now AND "j0"."Generation" = @generation AND "j0"."ControlRevision" = @control AND "j0"."PolicyRevision" = @revision
LIMIT 2;
-- Executed 2 times
SELECT "b"."WorkspaceId", "b"."AccountId", "b"."JobId", "b"."NextBefore", "b"."UpperBound"
FROM "BackfillCursor" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."AccountId" = @account AND "b"."JobId" = @job_Id
LIMIT 2;
SELECT EXISTS (
    SELECT 1
    FROM "Peer" AS "p"
    WHERE "p"."WorkspaceId" = @workspace AND "p"."AccountId" = @account AND "p"."Id" = @owned_Item1_PeerId AND "p"."Kind" = @kind AND "p"."SourceId" = @source);
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
UPDATE "ArchiveJob" SET "AttemptId" = @p0, "Status" = @p1
WHERE "AccountId" = @p2 AND "Id" = @p3 AND "WorkspaceId" = @p4
RETURNING 1;
INSERT INTO "BackfillCursor" ("AccountId", "JobId", "WorkspaceId", "NextBefore", "UpperBound")
VALUES (@p0, @p1, @p2, @p3, @p4);
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
UPDATE "JobAttempt" SET "Result" = @p0
WHERE "AccountId" = @p1 AND "Id" = @p2 AND "JobId" = @p3 AND "WorkspaceId" = @p4
RETURNING 1;
COMMIT;

-- RetryTelegramHistory
BEGIN IMMEDIATE;
SELECT EXISTS (
    SELECT 1
    FROM "AccountControl" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Generation" = @generation AND "a"."Revision" = @control AND "a"."PolicyRevision" = @policy AND "a"."SourceEnabled" AND NOT ("a"."Paused"));
SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Id", "a"."AttemptId", "a"."Condition", "a"."EligibleAt", "a"."Episode", "a"."Failures", "a"."Kind", "a"."MediaId", "a"."PeerId", "a"."Progress", "a"."Status", "a"."Target", "j0"."WorkspaceId", "j0"."AccountId", "j0"."JobId", "j0"."Id", "j0"."ControlRevision", "j0"."Episode", "j0"."ExpiresAt", "j0"."Generation", "j0"."Owner", "j0"."PolicyRevision", "j0"."Result"
FROM "ArchiveJob" AS "a"
INNER JOIN (
    SELECT "j"."WorkspaceId", "j"."AccountId", "j"."JobId", "j"."Id", "j"."ControlRevision", "j"."Episode", "j"."ExpiresAt", "j"."Generation", "j"."Owner", "j"."PolicyRevision", "j"."Result"
    FROM "JobAttempt" AS "j"
    WHERE "j"."WorkspaceId" = @workspace2 AND "j"."AccountId" = @account3
) AS "j0" ON "a"."Id" = "j0"."JobId" AND @token = "j0"."Id"
INNER JOIN "Peer" AS "p" ON "a"."WorkspaceId" = "p"."WorkspaceId" AND "a"."AccountId" = "p"."AccountId" AND "a"."PeerId" = "p"."Id"
WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Id" = @id AND "a"."Status" = 2 AND "a"."AttemptId" = @token6 AND "p"."Selected" AND "j0"."Result" IS NULL AND "j0"."Episode" = "a"."Episode" AND "j0"."Owner" = @_owner AND "j0"."ExpiresAt" > @now AND "j0"."Generation" = @generation AND "j0"."ControlRevision" = @control AND "j0"."PolicyRevision" = @revision
LIMIT 2;
SELECT "b"."WorkspaceId", "b"."AccountId", "b"."JobId", "b"."NextBefore", "b"."UpperBound"
FROM "BackfillCursor" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."AccountId" = @account AND "b"."JobId" = @job_Id
LIMIT 2;
SELECT EXISTS (
    SELECT 1
    FROM "Peer" AS "p"
    WHERE "p"."WorkspaceId" = @workspace AND "p"."AccountId" = @account AND "p"."Id" = @owned_Item1_PeerId AND "p"."Kind" = @kind AND "p"."SourceId" = @source);
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
UPDATE "ArchiveJob" SET "AttemptId" = @p0, "EligibleAt" = @p1, "Failures" = @p2, "Status" = @p3
WHERE "AccountId" = @p4 AND "Id" = @p5 AND "WorkspaceId" = @p6
RETURNING 1;
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
UPDATE "JobAttempt" SET "Result" = @p0
WHERE "AccountId" = @p1 AND "Id" = @p2 AND "JobId" = @p3 AND "WorkspaceId" = @p4
RETURNING 1;
COMMIT;

-- RecoverBulkWork
BEGIN IMMEDIATE;
SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Id", "a"."AttemptId", "a"."Condition", "a"."EligibleAt", "a"."Episode", "a"."Failures", "a"."Kind", "a"."MediaId", "a"."PeerId", "a"."Progress", "a"."Status", "a"."Target", "j0"."WorkspaceId", "j0"."AccountId", "j0"."JobId", "j0"."Id", "j0"."ControlRevision", "j0"."Episode", "j0"."ExpiresAt", "j0"."Generation", "j0"."Owner", "j0"."PolicyRevision", "j0"."Result"
FROM "ArchiveJob" AS "a"
INNER JOIN (
    SELECT "j"."WorkspaceId", "j"."AccountId", "j"."JobId", "j"."Id", "j"."ControlRevision", "j"."Episode", "j"."ExpiresAt", "j"."Generation", "j"."Owner", "j"."PolicyRevision", "j"."Result"
    FROM "JobAttempt" AS "j"
    WHERE "j"."WorkspaceId" = @workspace2 AND "j"."AccountId" = @account3 AND "j"."Result" IS NULL
) AS "j0" ON "a"."Id" = "j0"."JobId" AND "a"."AttemptId" = "j0"."Id"
WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Status" = 2 AND "a"."Kind" <> 1 AND ("j0"."Owner" <> @_owner OR "j0"."Id" <> @liveId OR "j0"."ExpiresAt" <= @now)
ORDER BY "a"."Id"
LIMIT @p;
COMMIT;

-- TryClaimMediaTransferPressure
BEGIN IMMEDIATE;
SELECT EXISTS (
    SELECT 1
    FROM "AccountControl" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Generation" = @generation AND "a"."Revision" = @control AND "a"."PolicyRevision" = @policy AND "a"."SourceEnabled" AND NOT ("a"."Paused"));
SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Id", "a"."AttemptId", "a"."Condition", "a"."EligibleAt", "a"."Episode", "a"."Failures", "a"."Kind", "a"."MediaId", "a"."PeerId", "a"."Progress", "a"."Status", "a"."Target", "j0"."WorkspaceId", "j0"."AccountId", "j0"."JobId", "j0"."Id", "j0"."ControlRevision", "j0"."Episode", "j0"."ExpiresAt", "j0"."Generation", "j0"."Owner", "j0"."PolicyRevision", "j0"."Result"
FROM "ArchiveJob" AS "a"
INNER JOIN (
    SELECT "j"."WorkspaceId", "j"."AccountId", "j"."JobId", "j"."Id", "j"."ControlRevision", "j"."Episode", "j"."ExpiresAt", "j"."Generation", "j"."Owner", "j"."PolicyRevision", "j"."Result"
    FROM "JobAttempt" AS "j"
    WHERE "j"."WorkspaceId" = @workspace2 AND "j"."AccountId" = @account3 AND "j"."Result" IS NULL
) AS "j0" ON "a"."Id" = "j0"."JobId" AND "a"."AttemptId" = "j0"."Id"
WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Status" = 2 AND "a"."Kind" <> 1 AND ("j0"."Owner" <> @_owner OR "j0"."Id" <> @liveId OR "j0"."ExpiresAt" <= @now)
ORDER BY "a"."Id"
LIMIT @p;
SELECT "a"."WorkspaceId", "a"."AccountId"
FROM "ArchiveJob" AS "a"
WHERE "a"."Status" = 2
LIMIT @p;
SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Id", "a"."AttemptId", "a"."Condition", "a"."EligibleAt", "a"."Episode", "a"."Failures", "a"."Kind", "a"."MediaId", "a"."PeerId", "a"."Progress", "a"."Status", "a"."Target", "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId", "m"."WorkspaceId", "m"."AccountId", "m"."Id", "m"."FileName", "m"."Kind", "m"."Length", "m"."Mime", "m"."ObservationId", "m"."Position", "m"."ProtectedLocator", "m"."ProtectedMetadata", "m"."SourceId", "m1"."WorkspaceId", "m1"."AccountId", "m1"."Id", "m1"."BatchId", "m1"."Body", "m1"."Deleted", "m1"."Disposition", "m1"."EditedAt", "m1"."MessageId", "m1"."Ordinal", "m1"."Outgoing", "m1"."Pts", "m1"."ReplyTo", "m1"."SenderDisplay", "m1"."SenderId", "m1"."SenderKind", "m1"."SentAt", "m1"."SourceIdentity", "m1"."StreamId", "m1"."StreamKind", "m2"."WorkspaceId", "m2"."AccountId", "m2"."Id", "m2"."PeerId", "m2"."SourceId", "m0"."WorkspaceId", "m0"."AccountId", "m0"."MediaId", "m0"."BlobId", "m0"."Checked", "m0"."Damaged", "m0"."Digest", "m0"."JobId", "m0"."Phase", "m0"."Preview", "m0"."Received", "m0"."RefreshedLocator", "m0"."Reserved", "b"."WorkspaceId", "b"."AccountId", "b"."Id", "b"."StorageKey"
FROM "ArchiveJob" AS "a"
INNER JOIN "Peer" AS "p" ON "a"."WorkspaceId" = "p"."WorkspaceId" AND "a"."AccountId" = "p"."AccountId" AND "a"."PeerId" = "p"."Id"
LEFT JOIN "MediaRevision" AS "m" ON "a"."WorkspaceId" = "m"."WorkspaceId" AND "a"."AccountId" = "m"."AccountId" AND "a"."MediaId" = "m"."Id"
LEFT JOIN "MediaAcquisition" AS "m0" ON "m"."WorkspaceId" = "m0"."WorkspaceId" AND "m"."AccountId" = "m0"."AccountId" AND "m"."Id" = "m0"."MediaId"
LEFT JOIN "MessageObservationRow" AS "m1" ON "m"."WorkspaceId" = "m1"."WorkspaceId" AND "m"."AccountId" = "m1"."AccountId" AND "m"."ObservationId" = "m1"."Id"
LEFT JOIN "Message" AS "m2" ON "m1"."WorkspaceId" = "m2"."WorkspaceId" AND "m1"."AccountId" = "m2"."AccountId" AND "m1"."MessageId" = "m2"."Id"
LEFT JOIN "Blob" AS "b" ON "m0"."WorkspaceId" = "b"."WorkspaceId" AND "m0"."AccountId" = "b"."AccountId" AND "m0"."BlobId" = "b"."Id"
WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Kind" = 3 AND "p"."Selected" AND "m"."WorkspaceId" IS NOT NULL AND "m"."AccountId" IS NOT NULL AND "m"."Id" IS NOT NULL AND "m"."SourceId" IS NOT NULL AND "m"."ProtectedLocator" IS NOT NULL AND ("m0"."WorkspaceId" IS NULL OR "m0"."AccountId" IS NULL OR "m0"."MediaId" IS NULL OR (NOT ("m0"."Damaged") AND ("m0"."Phase" <> 5 OR "m0"."Phase" IS NULL))) AND ("a"."Status" = 1 OR ("a"."EligibleAt" <= @now AND ("a"."Status" = 3 OR ("a"."Status" = 4 AND "a"."Condition" >= 1 AND "a"."Condition" <= 5))))
ORDER BY "a"."Id"
LIMIT 1;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
UPDATE "ArchiveJob" SET "Condition" = @p0, "EligibleAt" = @p1, "Status" = @p2
WHERE "AccountId" = @p3 AND "Id" = @p4 AND "WorkspaceId" = @p5
RETURNING 1;
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
COMMIT;

-- RecheckMediaStorage
BEGIN IMMEDIATE;
SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Id", "a"."AttemptId", "a"."Condition", "a"."EligibleAt", "a"."Episode", "a"."Failures", "a"."Kind", "a"."MediaId", "a"."PeerId", "a"."Progress", "a"."Status", "a"."Target", "t0"."WorkspaceId", "t0"."AccountId", "t0"."ActiveTelegramUserId", "t0"."Name", "t0"."SortName", "t0"."TelegramUserId", "a0"."WorkspaceId", "a0"."AccountId", "a0"."Generation", "a0"."Paused", "a0"."PolicyRevision", "a0"."Revision", "a0"."SourceEnabled", "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId", "m"."WorkspaceId", "m"."AccountId", "m"."Id", "m"."FileName", "m"."Kind", "m"."Length", "m"."Mime", "m"."ObservationId", "m"."Position", "m"."ProtectedLocator", "m"."ProtectedMetadata", "m"."SourceId", "m0"."WorkspaceId", "m0"."AccountId", "m0"."MediaId", "m0"."BlobId", "m0"."Checked", "m0"."Damaged", "m0"."Digest", "m0"."JobId", "m0"."Phase", "m0"."Preview", "m0"."Received", "m0"."RefreshedLocator", "m0"."Reserved"
FROM "ArchiveJob" AS "a"
INNER JOIN "TelegramAccount" AS "t0" ON "a"."WorkspaceId" = "t0"."WorkspaceId" AND "a"."AccountId" = "t0"."AccountId"
LEFT JOIN "AccountControl" AS "a0" ON "t0"."WorkspaceId" = "a0"."WorkspaceId" AND "t0"."AccountId" = "a0"."AccountId"
INNER JOIN "Peer" AS "p" ON "a"."WorkspaceId" = "p"."WorkspaceId" AND "a"."AccountId" = "p"."AccountId" AND "a"."PeerId" = "p"."Id"
LEFT JOIN "MediaRevision" AS "m" ON "a"."WorkspaceId" = "m"."WorkspaceId" AND "a"."AccountId" = "m"."AccountId" AND "a"."MediaId" = "m"."Id"
LEFT JOIN "MediaAcquisition" AS "m0" ON "m"."WorkspaceId" = "m0"."WorkspaceId" AND "m"."AccountId" = "m0"."AccountId" AND "m"."Id" = "m0"."MediaId"
WHERE "a"."WorkspaceId" = @workspace AND EXISTS (
    SELECT 1
    FROM "TelegramAccountGrant" AS "t"
    WHERE "t"."WorkspaceId" = @workspace1 AND "t"."UserId" = 1 AND "t"."AccountId" = "a"."AccountId") AND "a"."Id" = @id AND "a"."Kind" = 3
LIMIT 2;
SELECT COALESCE(SUM("m"."Reserved"), 0)
FROM "MediaAcquisition" AS "m"
WHERE "m"."JobId" <> @job AND "m"."Reserved" > 0;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
UPDATE "ArchiveJob" SET "Condition" = @p0, "EligibleAt" = @p1, "Status" = @p2
WHERE "AccountId" = @p3 AND "Id" = @p4 AND "WorkspaceId" = @p5
RETURNING 1;
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
COMMIT;

-- TryClaimMediaTransfer
BEGIN IMMEDIATE;
SELECT EXISTS (
    SELECT 1
    FROM "AccountControl" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Generation" = @generation AND "a"."Revision" = @control AND "a"."PolicyRevision" = @policy AND "a"."SourceEnabled" AND NOT ("a"."Paused"));
SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Id", "a"."AttemptId", "a"."Condition", "a"."EligibleAt", "a"."Episode", "a"."Failures", "a"."Kind", "a"."MediaId", "a"."PeerId", "a"."Progress", "a"."Status", "a"."Target", "j0"."WorkspaceId", "j0"."AccountId", "j0"."JobId", "j0"."Id", "j0"."ControlRevision", "j0"."Episode", "j0"."ExpiresAt", "j0"."Generation", "j0"."Owner", "j0"."PolicyRevision", "j0"."Result"
FROM "ArchiveJob" AS "a"
INNER JOIN (
    SELECT "j"."WorkspaceId", "j"."AccountId", "j"."JobId", "j"."Id", "j"."ControlRevision", "j"."Episode", "j"."ExpiresAt", "j"."Generation", "j"."Owner", "j"."PolicyRevision", "j"."Result"
    FROM "JobAttempt" AS "j"
    WHERE "j"."WorkspaceId" = @workspace2 AND "j"."AccountId" = @account3 AND "j"."Result" IS NULL
) AS "j0" ON "a"."Id" = "j0"."JobId" AND "a"."AttemptId" = "j0"."Id"
WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Status" = 2 AND "a"."Kind" <> 1 AND ("j0"."Owner" <> @_owner OR "j0"."Id" <> @liveId OR "j0"."ExpiresAt" <= @now)
ORDER BY "a"."Id"
LIMIT @p;
SELECT "a"."WorkspaceId", "a"."AccountId"
FROM "ArchiveJob" AS "a"
WHERE "a"."Status" = 2
LIMIT @p;
SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Id", "a"."AttemptId", "a"."Condition", "a"."EligibleAt", "a"."Episode", "a"."Failures", "a"."Kind", "a"."MediaId", "a"."PeerId", "a"."Progress", "a"."Status", "a"."Target", "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId", "m"."WorkspaceId", "m"."AccountId", "m"."Id", "m"."FileName", "m"."Kind", "m"."Length", "m"."Mime", "m"."ObservationId", "m"."Position", "m"."ProtectedLocator", "m"."ProtectedMetadata", "m"."SourceId", "m1"."WorkspaceId", "m1"."AccountId", "m1"."Id", "m1"."BatchId", "m1"."Body", "m1"."Deleted", "m1"."Disposition", "m1"."EditedAt", "m1"."MessageId", "m1"."Ordinal", "m1"."Outgoing", "m1"."Pts", "m1"."ReplyTo", "m1"."SenderDisplay", "m1"."SenderId", "m1"."SenderKind", "m1"."SentAt", "m1"."SourceIdentity", "m1"."StreamId", "m1"."StreamKind", "m2"."WorkspaceId", "m2"."AccountId", "m2"."Id", "m2"."PeerId", "m2"."SourceId", "m0"."WorkspaceId", "m0"."AccountId", "m0"."MediaId", "m0"."BlobId", "m0"."Checked", "m0"."Damaged", "m0"."Digest", "m0"."JobId", "m0"."Phase", "m0"."Preview", "m0"."Received", "m0"."RefreshedLocator", "m0"."Reserved", "b"."WorkspaceId", "b"."AccountId", "b"."Id", "b"."StorageKey"
FROM "ArchiveJob" AS "a"
INNER JOIN "Peer" AS "p" ON "a"."WorkspaceId" = "p"."WorkspaceId" AND "a"."AccountId" = "p"."AccountId" AND "a"."PeerId" = "p"."Id"
LEFT JOIN "MediaRevision" AS "m" ON "a"."WorkspaceId" = "m"."WorkspaceId" AND "a"."AccountId" = "m"."AccountId" AND "a"."MediaId" = "m"."Id"
LEFT JOIN "MediaAcquisition" AS "m0" ON "m"."WorkspaceId" = "m0"."WorkspaceId" AND "m"."AccountId" = "m0"."AccountId" AND "m"."Id" = "m0"."MediaId"
LEFT JOIN "MessageObservationRow" AS "m1" ON "m"."WorkspaceId" = "m1"."WorkspaceId" AND "m"."AccountId" = "m1"."AccountId" AND "m"."ObservationId" = "m1"."Id"
LEFT JOIN "Message" AS "m2" ON "m1"."WorkspaceId" = "m2"."WorkspaceId" AND "m1"."AccountId" = "m2"."AccountId" AND "m1"."MessageId" = "m2"."Id"
LEFT JOIN "Blob" AS "b" ON "m0"."WorkspaceId" = "b"."WorkspaceId" AND "m0"."AccountId" = "b"."AccountId" AND "m0"."BlobId" = "b"."Id"
WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Kind" = 3 AND "p"."Selected" AND "m"."WorkspaceId" IS NOT NULL AND "m"."AccountId" IS NOT NULL AND "m"."Id" IS NOT NULL AND "m"."SourceId" IS NOT NULL AND "m"."ProtectedLocator" IS NOT NULL AND ("m0"."WorkspaceId" IS NULL OR "m0"."AccountId" IS NULL OR "m0"."MediaId" IS NULL OR (NOT ("m0"."Damaged") AND ("m0"."Phase" <> 5 OR "m0"."Phase" IS NULL))) AND ("a"."Status" = 1 OR ("a"."EligibleAt" <= @now AND ("a"."Status" = 3 OR ("a"."Status" = 4 AND "a"."Condition" >= 1 AND "a"."Condition" <= 5))))
ORDER BY "a"."Id"
LIMIT 1;
SELECT COALESCE(SUM("m"."Reserved"), 0)
FROM "MediaAcquisition" AS "m"
WHERE "m"."JobId" <> @job AND "m"."Reserved" > 0;
SELECT "a"."Id", "a"."Identity", "a"."LastId", "a"."MediaInitialized"
FROM "ArchiveStore" AS "a"
WHERE "a"."Id" = 1
LIMIT 2;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
SELECT "s"."ProtectedPeers"
FROM "SourceCheckpoint" AS "s"
WHERE "s"."WorkspaceId" = @workspace AND "s"."AccountId" = @account
LIMIT 2;
UPDATE "ArchiveJob" SET "AttemptId" = @p0, "Status" = @p1
WHERE "AccountId" = @p2 AND "Id" = @p3 AND "WorkspaceId" = @p4
RETURNING 1;
UPDATE "ArchiveStore" SET "LastId" = @p0
WHERE "Id" = @p1
RETURNING 1;
INSERT INTO "Blob" ("AccountId", "Id", "WorkspaceId", "StorageKey")
VALUES (@p0, @p1, @p2, @p3);
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
INSERT INTO "JobAttempt" ("AccountId", "Id", "JobId", "WorkspaceId", "ControlRevision", "Episode", "ExpiresAt", "Generation", "Owner", "PolicyRevision", "Result")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9, @p10);
INSERT INTO "MediaAcquisition" ("AccountId", "MediaId", "WorkspaceId", "BlobId", "Checked", "Damaged", "Digest", "JobId", "Phase", "Preview", "Received", "RefreshedLocator", "Reserved")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9, @p10, @p11, @p12);
COMMIT;

-- DeferMediaTransfer
BEGIN IMMEDIATE;
SELECT EXISTS (
    SELECT 1
    FROM "AccountControl" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Generation" = @generation AND "a"."Revision" = @control AND "a"."PolicyRevision" = @policy AND "a"."SourceEnabled" AND NOT ("a"."Paused"));
SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Id", "a"."AttemptId", "a"."Condition", "a"."EligibleAt", "a"."Episode", "a"."Failures", "a"."Kind", "a"."MediaId", "a"."PeerId", "a"."Progress", "a"."Status", "a"."Target", "j0"."WorkspaceId", "j0"."AccountId", "j0"."JobId", "j0"."Id", "j0"."ControlRevision", "j0"."Episode", "j0"."ExpiresAt", "j0"."Generation", "j0"."Owner", "j0"."PolicyRevision", "j0"."Result"
FROM "ArchiveJob" AS "a"
INNER JOIN (
    SELECT "j"."WorkspaceId", "j"."AccountId", "j"."JobId", "j"."Id", "j"."ControlRevision", "j"."Episode", "j"."ExpiresAt", "j"."Generation", "j"."Owner", "j"."PolicyRevision", "j"."Result"
    FROM "JobAttempt" AS "j"
    WHERE "j"."WorkspaceId" = @workspace2 AND "j"."AccountId" = @account3
) AS "j0" ON "a"."Id" = "j0"."JobId" AND @token = "j0"."Id"
INNER JOIN "Peer" AS "p" ON "a"."WorkspaceId" = "p"."WorkspaceId" AND "a"."AccountId" = "p"."AccountId" AND "a"."PeerId" = "p"."Id"
WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Id" = @id AND "a"."Status" = 2 AND "a"."AttemptId" = @token6 AND "p"."Selected" AND "j0"."Result" IS NULL AND "j0"."Episode" = "a"."Episode" AND "j0"."Owner" = @_owner AND "j0"."ExpiresAt" > @now AND "j0"."Generation" = @generation AND "j0"."ControlRevision" = @control AND "j0"."PolicyRevision" = @revision
LIMIT 2;
SELECT "m"."WorkspaceId", "m"."AccountId", "m"."MediaId", "m"."BlobId", "m"."Checked", "m"."Damaged", "m"."Digest", "m"."JobId", "m"."Phase", "m"."Preview", "m"."Received", "m"."RefreshedLocator", "m"."Reserved", "b"."WorkspaceId", "b"."AccountId", "b"."Id", "b"."StorageKey"
FROM "MediaAcquisition" AS "m"
INNER JOIN "Blob" AS "b" ON "m"."WorkspaceId" = "b"."WorkspaceId" AND "m"."AccountId" = "b"."AccountId" AND "m"."BlobId" = "b"."Id"
WHERE "m"."WorkspaceId" = @workspace AND "m"."AccountId" = @account AND "m"."MediaId" = @revision
LIMIT 2;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
UPDATE "ArchiveJob" SET "AttemptId" = @p0, "Condition" = @p1, "Status" = @p2
WHERE "AccountId" = @p3 AND "Id" = @p4 AND "WorkspaceId" = @p5
RETURNING 1;
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
UPDATE "JobAttempt" SET "Result" = @p0
WHERE "AccountId" = @p1 AND "Id" = @p2 AND "JobId" = @p3 AND "WorkspaceId" = @p4
RETURNING 1;
UPDATE "MediaAcquisition" SET "Reserved" = @p0
WHERE "AccountId" = @p1 AND "MediaId" = @p2 AND "WorkspaceId" = @p3
RETURNING 1;
COMMIT;

-- RetryJob
BEGIN IMMEDIATE;
SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Id", "a"."AttemptId", "a"."Condition", "a"."EligibleAt", "a"."Episode", "a"."Failures", "a"."Kind", "a"."MediaId", "a"."PeerId", "a"."Progress", "a"."Status", "a"."Target", "t0"."WorkspaceId", "t0"."AccountId", "t0"."ActiveTelegramUserId", "t0"."Name", "t0"."SortName", "t0"."TelegramUserId", "a0"."WorkspaceId", "a0"."AccountId", "a0"."Generation", "a0"."Paused", "a0"."PolicyRevision", "a0"."Revision", "a0"."SourceEnabled", "p"."WorkspaceId", "p"."AccountId", "p"."Id", "p"."Kind", "p"."Name", "p"."SearchId", "p"."Selected", "p"."SortName", "p"."SourceId"
FROM "ArchiveJob" AS "a"
INNER JOIN "TelegramAccount" AS "t0" ON "a"."WorkspaceId" = "t0"."WorkspaceId" AND "a"."AccountId" = "t0"."AccountId"
LEFT JOIN "AccountControl" AS "a0" ON "t0"."WorkspaceId" = "a0"."WorkspaceId" AND "t0"."AccountId" = "a0"."AccountId"
INNER JOIN "Peer" AS "p" ON "a"."WorkspaceId" = "p"."WorkspaceId" AND "a"."AccountId" = "p"."AccountId" AND "a"."PeerId" = "p"."Id"
WHERE "a"."WorkspaceId" = @workspace AND EXISTS (
    SELECT 1
    FROM "TelegramAccountGrant" AS "t"
    WHERE "t"."WorkspaceId" = @workspace1 AND "t"."UserId" = 1 AND "t"."AccountId" = "a"."AccountId") AND "a"."Id" = @id
LIMIT 2;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
UPDATE "ArchiveJob" SET "Condition" = @p0, "Episode" = @p1, "Status" = @p2
WHERE "AccountId" = @p3 AND "Id" = @p4 AND "WorkspaceId" = @p5
RETURNING 1;
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
COMMIT;

-- SuspendBulkWork
BEGIN IMMEDIATE;
UPDATE "JobAttempt" AS "j"
SET "Result" = @p
WHERE "j"."WorkspaceId" = @workspace AND "j"."AccountId" = @account AND "j"."Result" IS NULL AND EXISTS (
    SELECT 1
    FROM "ArchiveJob" AS "a"
    WHERE "a"."WorkspaceId" = @workspace2 AND "a"."AccountId" = @account3 AND "a"."Status" = 2 AND "a"."Id" = "j"."JobId");
UPDATE "ArchiveJob" AS "a"
SET "Status" = @p,
    "AttemptId" = NULL
WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Status" = 2;
UPDATE "MediaAcquisition" AS "m"
SET "Reserved" = @p
WHERE "m"."WorkspaceId" = @workspace AND "m"."AccountId" = @account AND "m"."Reserved" > 0;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
COMMIT;

-- TryCommitMediaChunk
BEGIN IMMEDIATE;
SELECT EXISTS (
    SELECT 1
    FROM "AccountControl" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Generation" = @generation AND "a"."Revision" = @control AND "a"."PolicyRevision" = @policy AND "a"."SourceEnabled" AND NOT ("a"."Paused"));
SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Id", "a"."AttemptId", "a"."Condition", "a"."EligibleAt", "a"."Episode", "a"."Failures", "a"."Kind", "a"."MediaId", "a"."PeerId", "a"."Progress", "a"."Status", "a"."Target", "j0"."WorkspaceId", "j0"."AccountId", "j0"."JobId", "j0"."Id", "j0"."ControlRevision", "j0"."Episode", "j0"."ExpiresAt", "j0"."Generation", "j0"."Owner", "j0"."PolicyRevision", "j0"."Result"
FROM "ArchiveJob" AS "a"
INNER JOIN (
    SELECT "j"."WorkspaceId", "j"."AccountId", "j"."JobId", "j"."Id", "j"."ControlRevision", "j"."Episode", "j"."ExpiresAt", "j"."Generation", "j"."Owner", "j"."PolicyRevision", "j"."Result"
    FROM "JobAttempt" AS "j"
    WHERE "j"."WorkspaceId" = @workspace2 AND "j"."AccountId" = @account3
) AS "j0" ON "a"."Id" = "j0"."JobId" AND @token = "j0"."Id"
INNER JOIN "Peer" AS "p" ON "a"."WorkspaceId" = "p"."WorkspaceId" AND "a"."AccountId" = "p"."AccountId" AND "a"."PeerId" = "p"."Id"
WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Id" = @id AND "a"."Status" = 2 AND "a"."AttemptId" = @token6 AND "p"."Selected" AND "j0"."Result" IS NULL AND "j0"."Episode" = "a"."Episode" AND "j0"."Owner" = @_owner AND "j0"."ExpiresAt" > @now AND "j0"."Generation" = @generation AND "j0"."ControlRevision" = @control AND "j0"."PolicyRevision" = @revision
LIMIT 2;
SELECT "m"."WorkspaceId", "m"."AccountId", "m"."MediaId", "m"."BlobId", "m"."Checked", "m"."Damaged", "m"."Digest", "m"."JobId", "m"."Phase", "m"."Preview", "m"."Received", "m"."RefreshedLocator", "m"."Reserved", "b"."WorkspaceId", "b"."AccountId", "b"."Id", "b"."StorageKey"
FROM "MediaAcquisition" AS "m"
INNER JOIN "Blob" AS "b" ON "m"."WorkspaceId" = "b"."WorkspaceId" AND "m"."AccountId" = "b"."AccountId" AND "m"."BlobId" = "b"."Id"
WHERE "m"."WorkspaceId" = @workspace AND "m"."AccountId" = @account AND "m"."MediaId" = @revision
LIMIT 2;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
UPDATE "ArchiveJob" SET "AttemptId" = @p0, "Episode" = @p1, "Progress" = @p2, "Status" = @p3
WHERE "AccountId" = @p4 AND "Id" = @p5 AND "WorkspaceId" = @p6
RETURNING 1;
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
UPDATE "JobAttempt" SET "Result" = @p0
WHERE "AccountId" = @p1 AND "Id" = @p2 AND "JobId" = @p3 AND "WorkspaceId" = @p4
RETURNING 1;
UPDATE "MediaAcquisition" SET "Digest" = @p0, "Phase" = @p1, "Received" = @p2, "RefreshedLocator" = @p3, "Reserved" = @p4
WHERE "AccountId" = @p5 AND "MediaId" = @p6 AND "WorkspaceId" = @p7
RETURNING 1;
INSERT INTO "VerifiedChunk" ("AccountId", "BlobId", "Offset", "WorkspaceId", "Digest", "Length")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5);
COMMIT;

-- TryCommitMediaVerification
BEGIN IMMEDIATE;
SELECT EXISTS (
    SELECT 1
    FROM "AccountControl" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Generation" = @generation AND "a"."Revision" = @control AND "a"."PolicyRevision" = @policy AND "a"."SourceEnabled" AND NOT ("a"."Paused"));
SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Id", "a"."AttemptId", "a"."Condition", "a"."EligibleAt", "a"."Episode", "a"."Failures", "a"."Kind", "a"."MediaId", "a"."PeerId", "a"."Progress", "a"."Status", "a"."Target", "j0"."WorkspaceId", "j0"."AccountId", "j0"."JobId", "j0"."Id", "j0"."ControlRevision", "j0"."Episode", "j0"."ExpiresAt", "j0"."Generation", "j0"."Owner", "j0"."PolicyRevision", "j0"."Result"
FROM "ArchiveJob" AS "a"
INNER JOIN (
    SELECT "j"."WorkspaceId", "j"."AccountId", "j"."JobId", "j"."Id", "j"."ControlRevision", "j"."Episode", "j"."ExpiresAt", "j"."Generation", "j"."Owner", "j"."PolicyRevision", "j"."Result"
    FROM "JobAttempt" AS "j"
    WHERE "j"."WorkspaceId" = @workspace2 AND "j"."AccountId" = @account3
) AS "j0" ON "a"."Id" = "j0"."JobId" AND @token = "j0"."Id"
INNER JOIN "Peer" AS "p" ON "a"."WorkspaceId" = "p"."WorkspaceId" AND "a"."AccountId" = "p"."AccountId" AND "a"."PeerId" = "p"."Id"
WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Id" = @id AND "a"."Status" = 2 AND "a"."AttemptId" = @token6 AND "p"."Selected" AND "j0"."Result" IS NULL AND "j0"."Episode" = "a"."Episode" AND "j0"."Owner" = @_owner AND "j0"."ExpiresAt" > @now AND "j0"."Generation" = @generation AND "j0"."ControlRevision" = @control AND "j0"."PolicyRevision" = @revision
LIMIT 2;
SELECT "m"."WorkspaceId", "m"."AccountId", "m"."MediaId", "m"."BlobId", "m"."Checked", "m"."Damaged", "m"."Digest", "m"."JobId", "m"."Phase", "m"."Preview", "m"."Received", "m"."RefreshedLocator", "m"."Reserved", "b"."WorkspaceId", "b"."AccountId", "b"."Id", "b"."StorageKey"
FROM "MediaAcquisition" AS "m"
INNER JOIN "Blob" AS "b" ON "m"."WorkspaceId" = "b"."WorkspaceId" AND "m"."AccountId" = "b"."AccountId" AND "m"."BlobId" = "b"."Id"
WHERE "m"."WorkspaceId" = @workspace AND "m"."AccountId" = @account AND "m"."MediaId" = @revision
LIMIT 2;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
UPDATE "ArchiveJob" SET "AttemptId" = @p0, "Episode" = @p1, "Status" = @p2
WHERE "AccountId" = @p3 AND "Id" = @p4 AND "WorkspaceId" = @p5
RETURNING 1;
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
UPDATE "JobAttempt" SET "Result" = @p0
WHERE "AccountId" = @p1 AND "Id" = @p2 AND "JobId" = @p3 AND "WorkspaceId" = @p4
RETURNING 1;
UPDATE "MediaAcquisition" SET "Checked" = @p0, "Phase" = @p1
WHERE "AccountId" = @p2 AND "MediaId" = @p3 AND "WorkspaceId" = @p4
RETURNING 1;
COMMIT;

-- TryCommitMediaVerificationPublish
BEGIN IMMEDIATE;
SELECT EXISTS (
    SELECT 1
    FROM "AccountControl" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Generation" = @generation AND "a"."Revision" = @control AND "a"."PolicyRevision" = @policy AND "a"."SourceEnabled" AND NOT ("a"."Paused"));
SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Id", "a"."AttemptId", "a"."Condition", "a"."EligibleAt", "a"."Episode", "a"."Failures", "a"."Kind", "a"."MediaId", "a"."PeerId", "a"."Progress", "a"."Status", "a"."Target", "j0"."WorkspaceId", "j0"."AccountId", "j0"."JobId", "j0"."Id", "j0"."ControlRevision", "j0"."Episode", "j0"."ExpiresAt", "j0"."Generation", "j0"."Owner", "j0"."PolicyRevision", "j0"."Result"
FROM "ArchiveJob" AS "a"
INNER JOIN (
    SELECT "j"."WorkspaceId", "j"."AccountId", "j"."JobId", "j"."Id", "j"."ControlRevision", "j"."Episode", "j"."ExpiresAt", "j"."Generation", "j"."Owner", "j"."PolicyRevision", "j"."Result"
    FROM "JobAttempt" AS "j"
    WHERE "j"."WorkspaceId" = @workspace2 AND "j"."AccountId" = @account3
) AS "j0" ON "a"."Id" = "j0"."JobId" AND @token = "j0"."Id"
INNER JOIN "Peer" AS "p" ON "a"."WorkspaceId" = "p"."WorkspaceId" AND "a"."AccountId" = "p"."AccountId" AND "a"."PeerId" = "p"."Id"
WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Id" = @id AND "a"."Status" = 2 AND "a"."AttemptId" = @token6 AND "p"."Selected" AND "j0"."Result" IS NULL AND "j0"."Episode" = "a"."Episode" AND "j0"."Owner" = @_owner AND "j0"."ExpiresAt" > @now AND "j0"."Generation" = @generation AND "j0"."ControlRevision" = @control AND "j0"."PolicyRevision" = @revision
LIMIT 2;
SELECT "m"."WorkspaceId", "m"."AccountId", "m"."MediaId", "m"."BlobId", "m"."Checked", "m"."Damaged", "m"."Digest", "m"."JobId", "m"."Phase", "m"."Preview", "m"."Received", "m"."RefreshedLocator", "m"."Reserved", "b"."WorkspaceId", "b"."AccountId", "b"."Id", "b"."StorageKey"
FROM "MediaAcquisition" AS "m"
INNER JOIN "Blob" AS "b" ON "m"."WorkspaceId" = "b"."WorkspaceId" AND "m"."AccountId" = "b"."AccountId" AND "m"."BlobId" = "b"."Id"
WHERE "m"."WorkspaceId" = @workspace AND "m"."AccountId" = @account AND "m"."MediaId" = @revision
LIMIT 2;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
UPDATE "ArchiveJob" SET "AttemptId" = @p0, "Status" = @p1
WHERE "AccountId" = @p2 AND "Id" = @p3 AND "WorkspaceId" = @p4
RETURNING 1;
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
UPDATE "JobAttempt" SET "Result" = @p0
WHERE "AccountId" = @p1 AND "Id" = @p2 AND "JobId" = @p3 AND "WorkspaceId" = @p4
RETURNING 1;
UPDATE "MediaAcquisition" SET "Checked" = @p0, "Phase" = @p1
WHERE "AccountId" = @p2 AND "MediaId" = @p3 AND "WorkspaceId" = @p4
RETURNING 1;
COMMIT;

-- FindAvailableOriginal
BEGIN;
SELECT "m"."WorkspaceId", "m"."AccountId", "m"."MediaId", "m"."BlobId", "m"."Checked", "m"."Damaged", "m"."Digest", "m"."JobId", "m"."Phase", "m"."Preview", "m"."Received", "m"."RefreshedLocator", "m"."Reserved", "b"."WorkspaceId", "b"."AccountId", "b"."Id", "b"."StorageKey"
FROM "MediaAcquisition" AS "m"
INNER JOIN "Blob" AS "b" ON "m"."WorkspaceId" = "b"."WorkspaceId" AND "m"."AccountId" = "b"."AccountId" AND "m"."BlobId" = "b"."Id"
WHERE "m"."WorkspaceId" = @workspace AND "m"."AccountId" = @account AND "m"."MediaId" = @revision AND "m"."Phase" = 5 AND NOT ("m"."Damaged")
LIMIT 2;
SELECT "v"."WorkspaceId", "v"."AccountId", "v"."BlobId", "v"."Offset", "v"."Digest", "v"."Length"
FROM "VerifiedChunk" AS "v"
WHERE "v"."WorkspaceId" = @workspace AND "v"."AccountId" = @account AND "v"."BlobId" = @original_BlobId
ORDER BY "v"."Offset";
ROLLBACK;

-- TryAttachPublishedOriginal
BEGIN IMMEDIATE;
SELECT "m"."WorkspaceId", "m"."AccountId", "m"."MediaId", "m"."BlobId", "m"."Checked", "m"."Damaged", "m"."Digest", "m"."JobId", "m"."Phase", "m"."Preview", "m"."Received", "m"."RefreshedLocator", "m"."Reserved", "b"."WorkspaceId", "b"."AccountId", "b"."Id", "b"."StorageKey"
FROM "MediaAcquisition" AS "m"
INNER JOIN "Blob" AS "b" ON "m"."WorkspaceId" = "b"."WorkspaceId" AND "m"."AccountId" = "b"."AccountId" AND "m"."BlobId" = "b"."Id"
WHERE "m"."WorkspaceId" = @workspace AND "m"."AccountId" = @account AND "m"."MediaId" = @revision
LIMIT 2;
SELECT "j"."WorkspaceId", "j"."AccountId", "j"."JobId", "j"."Id", "j"."ControlRevision", "j"."Episode", "j"."ExpiresAt", "j"."Generation", "j"."Owner", "j"."PolicyRevision", "j"."Result"
FROM "JobAttempt" AS "j"
WHERE "j"."WorkspaceId" = @workspace AND "j"."AccountId" = @account AND "j"."Id" = @id AND "j"."JobId" = @job AND "j"."Owner" = @owner AND "j"."Generation" = @generation AND "j"."PolicyRevision" = @policy AND "j"."ControlRevision" = @control
LIMIT 2;
SELECT EXISTS (
    SELECT 1
    FROM "ArchiveJob" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Id" = @original_JobId AND "a"."Status" = 7);
COMMIT;

-- ReadReaderOriginal
BEGIN;
SELECT "b"."StorageKey", "m"."Received", "m"."Digest", "m"."Preview", "m1"."FileName"
FROM "MediaAcquisition" AS "m"
INNER JOIN (
    SELECT "m0"."Id", "m0"."FileName"
    FROM "MediaRevision" AS "m0"
    WHERE "m0"."WorkspaceId" = @workspace3 AND "m0"."AccountId" = @account4
) AS "m1" ON "m"."MediaId" = "m1"."Id"
INNER JOIN "Blob" AS "b" ON "m"."WorkspaceId" = "b"."WorkspaceId" AND "m"."AccountId" = "b"."AccountId" AND "m"."BlobId" = "b"."Id"
WHERE "m"."WorkspaceId" = @workspace AND "m"."AccountId" = @account AND "m"."MediaId" = @revision AND "m"."Phase" = 5 AND NOT ("m"."Damaged")
LIMIT 2;
ROLLBACK;

-- ReadReaderOriginalChunk
BEGIN;
SELECT "v"."WorkspaceId", "v"."AccountId", "v"."BlobId", "v"."Offset", "v"."Digest", "v"."Length"
FROM "VerifiedChunk" AS "v"
INNER JOIN (
    SELECT "m"."BlobId"
    FROM "MediaAcquisition" AS "m"
    INNER JOIN "Blob" AS "b" ON "m"."WorkspaceId" = "b"."WorkspaceId" AND "m"."AccountId" = "b"."AccountId" AND "m"."BlobId" = "b"."Id"
    WHERE "m"."WorkspaceId" = @workspace2 AND "m"."AccountId" = @account3 AND "m"."MediaId" = @revision AND "m"."Phase" = 5 AND NOT ("m"."Damaged") AND "b"."StorageKey" = @original_Key AND "m"."Digest" = @digest
) AS "s" ON "v"."BlobId" = "s"."BlobId"
WHERE "v"."WorkspaceId" = @workspace AND "v"."AccountId" = @account AND "v"."Offset" <= @offset
ORDER BY "v"."Offset" DESC
LIMIT 1;
ROLLBACK;

-- ReadArchiveJobs
BEGIN;
SELECT "a0"."Id", "a0"."AccountId", "t0"."Name", "a0"."Kind", "a0"."Status", "a0"."Condition", "a0"."Progress", "a0"."Failures", "a0"."EligibleAt", "a1"."SourceEnabled", "a1"."Paused", "p"."Selected", CASE
    WHEN "m"."WorkspaceId" IS NOT NULL AND "m"."AccountId" IS NOT NULL AND "m0"."WorkspaceId" IS NOT NULL AND "m0"."AccountId" IS NOT NULL AND "m0"."MediaId" IS NOT NULL AND "m0"."Phase" = 5 AND NOT ("m0"."Damaged") THEN "m"."Id"
END AS "Original", CASE
    WHEN "m"."WorkspaceId" IS NULL OR "m"."AccountId" IS NULL OR "m"."Id" IS NULL OR "m0"."WorkspaceId" IS NULL OR "m0"."AccountId" IS NULL OR "m0"."MediaId" IS NULL THEN NULL
    ELSE "m0"."Preview"
END AS "Preview"
FROM (
    SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Id", "a"."Condition", "a"."EligibleAt", "a"."Failures", "a"."Kind", "a"."MediaId", "a"."PeerId", "a"."Progress", "a"."Status"
    FROM "ArchiveJob" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND EXISTS (
        SELECT 1
        FROM "TelegramAccountGrant" AS "t"
        WHERE "t"."WorkspaceId" = @workspace1 AND "t"."UserId" = 1 AND "t"."AccountId" = "a"."AccountId") AND "a"."Id" > @start AND "a"."AccountId" = @key
    ORDER BY "a"."Id"
    LIMIT @p
) AS "a0"
INNER JOIN "TelegramAccount" AS "t0" ON "a0"."WorkspaceId" = "t0"."WorkspaceId" AND "a0"."AccountId" = "t0"."AccountId"
LEFT JOIN "AccountControl" AS "a1" ON "t0"."WorkspaceId" = "a1"."WorkspaceId" AND "t0"."AccountId" = "a1"."AccountId"
INNER JOIN "Peer" AS "p" ON "a0"."WorkspaceId" = "p"."WorkspaceId" AND "a0"."AccountId" = "p"."AccountId" AND "a0"."PeerId" = "p"."Id"
LEFT JOIN "MediaRevision" AS "m" ON "a0"."WorkspaceId" = "m"."WorkspaceId" AND "a0"."AccountId" = "m"."AccountId" AND "a0"."MediaId" = "m"."Id"
LEFT JOIN "MediaAcquisition" AS "m0" ON "m"."WorkspaceId" = "m0"."WorkspaceId" AND "m"."AccountId" = "m0"."AccountId" AND "m"."Id" = "m0"."MediaId"
ORDER BY "a0"."Id";
ROLLBACK;

-- ReadWorkSnapshot
BEGIN;
SELECT "a0"."Id", "a0"."AccountId", "t0"."Name", "a0"."Kind", "a0"."Status", "a0"."Condition", "a0"."Progress", "a0"."Failures", "a0"."EligibleAt", "a1"."SourceEnabled", "a1"."Paused", "p"."Selected", CASE
    WHEN "m"."WorkspaceId" IS NOT NULL AND "m"."AccountId" IS NOT NULL AND "m0"."WorkspaceId" IS NOT NULL AND "m0"."AccountId" IS NOT NULL AND "m0"."MediaId" IS NOT NULL AND "m0"."Phase" = 5 AND NOT ("m0"."Damaged") THEN "m"."Id"
END AS "Original", CASE
    WHEN "m"."WorkspaceId" IS NULL OR "m"."AccountId" IS NULL OR "m"."Id" IS NULL OR "m0"."WorkspaceId" IS NULL OR "m0"."AccountId" IS NULL OR "m0"."MediaId" IS NULL THEN NULL
    ELSE "m0"."Preview"
END AS "Preview"
FROM (
    SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Id", "a"."Condition", "a"."EligibleAt", "a"."Failures", "a"."Kind", "a"."MediaId", "a"."PeerId", "a"."Progress", "a"."Status"
    FROM "ArchiveJob" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND EXISTS (
        SELECT 1
        FROM "TelegramAccountGrant" AS "t"
        WHERE "t"."WorkspaceId" = @workspace1 AND "t"."UserId" = 1 AND "t"."AccountId" = "a"."AccountId") AND "a"."Id" > @start AND "a"."AccountId" = @key
    ORDER BY "a"."Id"
    LIMIT @p
) AS "a0"
INNER JOIN "TelegramAccount" AS "t0" ON "a0"."WorkspaceId" = "t0"."WorkspaceId" AND "a0"."AccountId" = "t0"."AccountId"
LEFT JOIN "AccountControl" AS "a1" ON "t0"."WorkspaceId" = "a1"."WorkspaceId" AND "t0"."AccountId" = "a1"."AccountId"
INNER JOIN "Peer" AS "p" ON "a0"."WorkspaceId" = "p"."WorkspaceId" AND "a0"."AccountId" = "p"."AccountId" AND "a0"."PeerId" = "p"."Id"
LEFT JOIN "MediaRevision" AS "m" ON "a0"."WorkspaceId" = "m"."WorkspaceId" AND "a0"."AccountId" = "m"."AccountId" AND "a0"."MediaId" = "m"."Id"
LEFT JOIN "MediaAcquisition" AS "m0" ON "m"."WorkspaceId" = "m0"."WorkspaceId" AND "m"."AccountId" = "m0"."AccountId" AND "m"."Id" = "m0"."MediaId"
ORDER BY "a0"."Id";
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
ROLLBACK;

-- MarkOriginalDamaged
BEGIN IMMEDIATE;
SELECT "m"."WorkspaceId", "m"."AccountId", "m"."MediaId", "m"."BlobId", "m"."Checked", "m"."Damaged", "m"."Digest", "m"."JobId", "m"."Phase", "m"."Preview", "m"."Received", "m"."RefreshedLocator", "m"."Reserved"
FROM "MediaAcquisition" AS "m"
WHERE "m"."WorkspaceId" = @workspace AND "m"."AccountId" = @account AND "m"."MediaId" = @revision AND "m"."Phase" = 5 AND NOT ("m"."Damaged")
LIMIT 2;
SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Id", "a"."AttemptId", "a"."Condition", "a"."EligibleAt", "a"."Episode", "a"."Failures", "a"."Kind", "a"."MediaId", "a"."PeerId", "a"."Progress", "a"."Status", "a"."Target"
FROM "ArchiveJob" AS "a"
WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Id" = @original_JobId
LIMIT 2;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
UPDATE "ArchiveJob" SET "Condition" = @p0, "Status" = @p1
WHERE "AccountId" = @p2 AND "Id" = @p3 AND "WorkspaceId" = @p4
RETURNING 1;
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
UPDATE "MediaAcquisition" SET "Damaged" = @p0
WHERE "AccountId" = @p1 AND "MediaId" = @p2 AND "WorkspaceId" = @p3
RETURNING 1;
COMMIT;

-- TrySaveTelegramRegistration
BEGIN IMMEDIATE;
SELECT "t"."WorkspaceId", "t"."Revision"
FROM "TelegramRegistration" AS "t"
WHERE "t"."WorkspaceId" = @workspace
LIMIT 2;
SELECT EXISTS (
    SELECT 1
    FROM "TelegramSession" AS "t"
    WHERE "t"."WorkspaceId" = @workspace AND "t"."Registration" IS NOT NULL);
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b"
WHERE "b"."WorkspaceId" = @workspace
LIMIT 2;
SELECT "b"."Id"
FROM "BrowserNotification" AS "b"
WHERE "b"."WorkspaceId" = @workspace AND "b"."CommittedAt" <= @cutoff
ORDER BY "b"."Id" DESC
LIMIT 1;
SELECT "a"."Id", "a"."Identity", "a"."LastId", "a"."MediaInitialized"
FROM "ArchiveStore" AS "a"
WHERE "a"."Id" = 1
LIMIT 2;
UPDATE "ArchiveStore" SET "LastId" = @p0
WHERE "Id" = @p1
RETURNING 1;
INSERT INTO "BrowserNotification" ("Id", "WorkspaceId", "AccountId", "CommittedAt", "Resource")
VALUES (@p0, @p1, @p2, @p3, @p4);
UPDATE "BrowserStream" SET "HighWater" = @p0
WHERE "WorkspaceId" = @p1
RETURNING 1;
INSERT INTO "SecurityAuditEvent" ("Id", "WorkspaceId", "AccountId", "Action", "ActorId", "At", "Revision")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6);
INSERT INTO "TelegramRegistration" ("WorkspaceId", "Revision")
VALUES (@p0, @p1);
COMMIT;

-- RenewBulkClaimUntilAsync
BEGIN IMMEDIATE;
SELECT EXISTS (
    SELECT 1
    FROM "AccountControl" AS "a"
    WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Generation" = @generation AND "a"."Revision" = @control AND "a"."PolicyRevision" = @policy AND "a"."SourceEnabled" AND NOT ("a"."Paused"));
SELECT "a"."WorkspaceId", "a"."AccountId", "a"."Id", "a"."AttemptId", "a"."Condition", "a"."EligibleAt", "a"."Episode", "a"."Failures", "a"."Kind", "a"."MediaId", "a"."PeerId", "a"."Progress", "a"."Status", "a"."Target", "j0"."WorkspaceId", "j0"."AccountId", "j0"."JobId", "j0"."Id", "j0"."ControlRevision", "j0"."Episode", "j0"."ExpiresAt", "j0"."Generation", "j0"."Owner", "j0"."PolicyRevision", "j0"."Result"
FROM "ArchiveJob" AS "a"
INNER JOIN (
    SELECT "j"."WorkspaceId", "j"."AccountId", "j"."JobId", "j"."Id", "j"."ControlRevision", "j"."Episode", "j"."ExpiresAt", "j"."Generation", "j"."Owner", "j"."PolicyRevision", "j"."Result"
    FROM "JobAttempt" AS "j"
    WHERE "j"."WorkspaceId" = @workspace2 AND "j"."AccountId" = @account3
) AS "j0" ON "a"."Id" = "j0"."JobId" AND @token = "j0"."Id"
INNER JOIN "Peer" AS "p" ON "a"."WorkspaceId" = "p"."WorkspaceId" AND "a"."AccountId" = "p"."AccountId" AND "a"."PeerId" = "p"."Id"
WHERE "a"."WorkspaceId" = @workspace AND "a"."AccountId" = @account AND "a"."Id" = @id AND "a"."Status" = 2 AND "a"."AttemptId" = @token6 AND "p"."Selected" AND "j0"."Result" IS NULL AND "j0"."Episode" = "a"."Episode" AND "j0"."Owner" = @_owner AND "j0"."ExpiresAt" > @now AND "j0"."Generation" = @generation AND "j0"."ControlRevision" = @control AND "j0"."PolicyRevision" = @revision
LIMIT 2;
UPDATE "JobAttempt" SET "ExpiresAt" = @p0
WHERE "AccountId" = @p1 AND "Id" = @p2 AND "JobId" = @p3 AND "WorkspaceId" = @p4
RETURNING 1;
COMMIT;

-- RequireFreshAuthorization
BEGIN IMMEDIATE;
SELECT "t"."WorkspaceId", "t"."AccountId", "t"."ActiveTelegramUserId", "t"."Name", "t"."SortName", "t"."TelegramUserId", "a"."WorkspaceId", "a"."AccountId", "a"."Generation", "a"."Paused", "a"."PolicyRevision", "a"."Revision", "a"."SourceEnabled", "t0"."WorkspaceId", "t0"."AccountId", "t0"."AttemptId", "t0"."Generation", "t0"."Phase", "t0"."Registration", "t0"."Revision", "t0"."UnconfirmedLogin", "t0"."WasPaused"
FROM "TelegramAccount" AS "t"
LEFT JOIN "AccountControl" AS "a" ON "t"."WorkspaceId" = "a"."WorkspaceId" AND "t"."AccountId" = "a"."AccountId"
LEFT JOIN "TelegramSession" AS "t0" ON "t"."WorkspaceId" = "t0"."WorkspaceId" AND "t"."AccountId" = "t0"."AccountId";
DELETE FROM "TelegramRegistration" AS "t";
-- Executed 29 times
UPDATE "AccountControl" SET "Generation" = @p0, "Revision" = @p1, "SourceEnabled" = @p2
WHERE "AccountId" = @p3 AND "WorkspaceId" = @p4
RETURNING 1;
-- Executed 29 times
UPDATE "TelegramSession" SET "Generation" = @p0, "Phase" = @p1, "Registration" = @p2, "Revision" = @p3
WHERE "AccountId" = @p4 AND "WorkspaceId" = @p5
RETURNING 1;
UPDATE "JobAttempt" AS "j"
SET "Result" = @p
WHERE "j"."Result" IS NULL AND EXISTS (
    SELECT 1
    FROM "ArchiveJob" AS "a"
    INNER JOIN "TelegramAccount" AS "t" ON "a"."WorkspaceId" = "t"."WorkspaceId" AND "a"."AccountId" = "t"."AccountId"
    LEFT JOIN "AccountControl" AS "a0" ON "t"."WorkspaceId" = "a0"."WorkspaceId" AND "t"."AccountId" = "a0"."AccountId"
    WHERE "a"."Status" = 2 AND NOT ("a0"."SourceEnabled") AND "a"."WorkspaceId" = "j"."WorkspaceId" AND "a"."AccountId" = "j"."AccountId" AND "a"."Id" = "j"."JobId");
UPDATE "MediaAcquisition" AS "m"
SET "Reserved" = @p
WHERE "m"."Reserved" > 0 AND EXISTS (
    SELECT 1
    FROM "ArchiveJob" AS "a"
    INNER JOIN "TelegramAccount" AS "t" ON "a"."WorkspaceId" = "t"."WorkspaceId" AND "a"."AccountId" = "t"."AccountId"
    LEFT JOIN "AccountControl" AS "a0" ON "t"."WorkspaceId" = "a0"."WorkspaceId" AND "t"."AccountId" = "a0"."AccountId"
    WHERE "a"."Status" = 2 AND NOT ("a0"."SourceEnabled") AND "a"."WorkspaceId" = "m"."WorkspaceId" AND "a"."AccountId" = "m"."AccountId" AND "a"."Id" = "m"."JobId");
UPDATE "ArchiveJob" AS "a"
SET "Status" = @p,
    "AttemptId" = NULL
FROM "TelegramAccount" AS "t"
LEFT JOIN "AccountControl" AS "a0" ON "t"."WorkspaceId" = "a0"."WorkspaceId" AND "t"."AccountId" = "a0"."AccountId"
WHERE "a"."Status" = 2 AND NOT ("a0"."SourceEnabled") AND "a"."WorkspaceId" = "t"."WorkspaceId" AND "a"."AccountId" = "t"."AccountId";
UPDATE "SourceCheckpoint" AS "s"
SET "Connection" = @p;
SELECT "b"."WorkspaceId", "b"."Epoch", "b"."Floor", "b"."HighWater"
FROM "BrowserStream" AS "b";
-- Executed 26 times
UPDATE "BrowserStream" SET "Epoch" = @p0, "Floor" = @p1
WHERE "WorkspaceId" = @p2
RETURNING 1;
COMMIT;

-- RebuildProjections
BEGIN IMMEDIATE;
SELECT "t"."WorkspaceId", "t"."AccountId", "t"."ActiveTelegramUserId", "t"."Name", "t"."SortName", "t"."TelegramUserId"
FROM "TelegramAccount" AS "t"
WHERE "t"."WorkspaceId" = @workspace AND "t"."AccountId" = @account
LIMIT 2;
DELETE FROM "SearchDocument" AS "s"
WHERE "s"."WorkspaceId" = @workspace AND "s"."AccountId" = @account;
DELETE FROM "CurrentConversation" AS "c"
WHERE "c"."WorkspaceId" = @workspace AND "c"."AccountId" = @account;
-- Executed 2 times
SELECT "m"."WorkspaceId", "m"."AccountId", "m"."Id", "m"."BatchId", "m"."Body", "m"."Deleted", "m"."Disposition", "m"."EditedAt", "m"."MessageId", "m"."Ordinal", "m"."Outgoing", "m"."Pts", "m"."ReplyTo", "m"."SenderDisplay", "m"."SenderId", "m"."SenderKind", "m"."SentAt", "m"."SourceIdentity", "m"."StreamId", "m"."StreamKind"
FROM "MessageObservationRow" AS "m"
WHERE "m"."WorkspaceId" = @workspace AND "m"."AccountId" = @account AND COALESCE((
    SELECT "o"."Disposition"
    FROM "ObservationResolution" AS "o"
    WHERE "o"."WorkspaceId" = @workspace2 AND "o"."AccountId" = @account3 AND "o"."ObservationId" = "m"."Id"
    ORDER BY "o"."Id" DESC
    LIMIT 1), "m"."Disposition") = 1 AND "m"."Id" > @after
ORDER BY "m"."Id"
LIMIT @p;
SELECT "m"."WorkspaceId", "m"."AccountId", "m"."Id", "m"."PeerId", "m"."SourceId", "c"."WorkspaceId", "c"."AccountId", "c"."MessageId", "c"."ObservationId", "c"."PeerId", "c"."SentAt", "c"."SourceId", "m0"."WorkspaceId", "m0"."AccountId", "m0"."Id", "m0"."BatchId", "m0"."Body", "m0"."Deleted", "m0"."Disposition", "m0"."EditedAt", "m0"."MessageId", "m0"."Ordinal", "m0"."Outgoing", "m0"."Pts", "m0"."ReplyTo", "m0"."SenderDisplay", "m0"."SenderId", "m0"."SenderKind", "m0"."SentAt", "m0"."SourceIdentity", "m0"."StreamId", "m0"."StreamKind"
FROM "Message" AS "m"
LEFT JOIN "CurrentConversation" AS "c" ON "m"."WorkspaceId" = "c"."WorkspaceId" AND "m"."AccountId" = "c"."AccountId" AND "m"."Id" = "c"."MessageId"
LEFT JOIN "MessageObservationRow" AS "m0" ON "c"."WorkspaceId" = "m0"."WorkspaceId" AND "c"."AccountId" = "m0"."AccountId" AND "c"."ObservationId" = "m0"."Id"
WHERE "m"."WorkspaceId" = @workspace AND "m"."AccountId" = @account AND "m"."Id" IN (@ids1, @ids2, @ids3, @ids4, @ids5, @ids6, @ids7, @ids8, @ids9, @ids10, @ids11, @ids12, @ids13, @ids14, @ids15, @ids16, @ids17, @ids18, @ids19, @ids20, @ids21, @ids22, @ids23, @ids24, @ids25, @ids26, @ids27, @ids28, @ids29, @ids30, @ids31, @ids32, @ids33, @ids34, @ids35, @ids36, @ids37, @ids38, @ids39, @ids40, @ids41, @ids42, @ids43, @ids44, @ids45, @ids46, @ids47, @ids48, @ids49, @ids50, @ids51, @ids52, @ids53, @ids54, @ids55, @ids56, @ids57, @ids58, @ids59, @ids60, @ids61, @ids62, @ids63, @ids64, @ids65, @ids66, @ids67, @ids68, @ids69, @ids70, @ids71, @ids72, @ids73, @ids74, @ids75, @ids76, @ids77, @ids78, @ids79, @ids80, @ids81, @ids82, @ids83, @ids84, @ids85, @ids86, @ids87, @ids88, @ids89, @ids90, @ids91, @ids92, @ids93, @ids94, @ids95, @ids96, @ids97, @ids98, @ids99, @ids100, @ids101, @ids102, @ids103, @ids104, @ids105, @ids106, @ids107, @ids108, @ids109, @ids110, @ids111, @ids112, @ids113, @ids114, @ids115, @ids116, @ids117, @ids118, @ids119, @ids120, @ids121, @ids122, @ids123, @ids124, @ids125, @ids126, @ids127, @ids128, @ids129, @ids130, @ids131, @ids132, @ids133, @ids134, @ids135, @ids136, @ids137, @ids138, @ids139, @ids140, @ids141, @ids142, @ids143, @ids144, @ids145, @ids146, @ids147, @ids148, @ids149, @ids150, @ids151, @ids152, @ids153, @ids154, @ids155, @ids156, @ids157, @ids158, @ids159, @ids160, @ids161, @ids162, @ids163, @ids164, @ids165, @ids166, @ids167, @ids168, @ids169, @ids170, @ids171, @ids172, @ids173, @ids174, @ids175, @ids176, @ids177, @ids178, @ids179, @ids180, @ids181, @ids182, @ids183, @ids184, @ids185, @ids186, @ids187, @ids188, @ids189, @ids190, @ids191, @ids192, @ids193, @ids194, @ids195, @ids196, @ids197, @ids198, @ids199, @ids200, @ids201, @ids202, @ids203, @ids204, @ids205, @ids206, @ids207, @ids208, @ids209, @ids210, @ids211, @ids212, @ids213, @ids214, @ids215, @ids216, @ids217, @ids218, @ids219, @ids220, @ids221, @ids222, @ids223, @ids224, @ids225, @ids226, @ids227, @ids228, @ids229, @ids230, @ids231, @ids232, @ids233, @ids234, @ids235, @ids236, @ids237, @ids238, @ids239, @ids240, @ids241, @ids242, @ids243, @ids244, @ids245, @ids246, @ids247, @ids248, @ids249, @ids250, @ids251, @ids252, @ids253, @ids254, @ids255, @ids256, @ids257, @ids258, @ids259, @ids260, @ids261, @ids262, @ids263, @ids264, @ids265, @ids266, @ids267, @ids268, @ids269, @ids270, @ids271, @ids272, @ids273, @ids274, @ids275, @ids276, @ids277, @ids278, @ids279, @ids280, @ids281, @ids282, @ids283, @ids284, @ids285, @ids286, @ids287, @ids288, @ids289, @ids290, @ids291, @ids292, @ids293, @ids294, @ids295, @ids296, @ids297, @ids298, @ids299, @ids300, @ids301, @ids302, @ids303, @ids304, @ids305, @ids306, @ids307, @ids308, @ids309, @ids310, @ids311, @ids312, @ids313, @ids314, @ids315, @ids316, @ids317, @ids318, @ids319, @ids320, @ids321, @ids322, @ids323, @ids324, @ids325, @ids326, @ids327, @ids328, @ids329, @ids330, @ids331, @ids332, @ids333, @ids334, @ids335, @ids336, @ids337, @ids338, @ids339, @ids340, @ids341, @ids342, @ids343, @ids344, @ids345, @ids346, @ids347, @ids348, @ids349, @ids350, @ids351, @ids352, @ids353, @ids354, @ids355, @ids356, @ids357, @ids358, @ids359, @ids360, @ids361, @ids362, @ids363, @ids364, @ids365, @ids366, @ids367, @ids368, @ids369, @ids370, @ids371, @ids372, @ids373, @ids374, @ids375, @ids376, @ids377, @ids378, @ids379, @ids380, @ids381, @ids382, @ids383, @ids384, @ids385, @ids386, @ids387, @ids388, @ids389, @ids390, @ids391, @ids392, @ids393, @ids394, @ids395, @ids396, @ids397, @ids398, @ids399, @ids400, @ids401, @ids402, @ids403, @ids404, @ids405, @ids406, @ids407, @ids408, @ids409, @ids410, @ids411, @ids412, @ids413, @ids414, @ids415, @ids416, @ids417, @ids418, @ids419, @ids420, @ids421, @ids422, @ids423, @ids424, @ids425, @ids426, @ids427, @ids428, @ids429, @ids430, @ids431, @ids432, @ids433, @ids434, @ids435, @ids436, @ids437, @ids438, @ids439, @ids440, @ids441, @ids442, @ids443, @ids444, @ids445, @ids446, @ids447, @ids448, @ids449, @ids450, @ids451, @ids452, @ids453, @ids454, @ids455, @ids456, @ids457, @ids458, @ids459, @ids460, @ids461, @ids462, @ids463, @ids464, @ids465, @ids466, @ids467, @ids468, @ids469, @ids470, @ids471, @ids472, @ids473, @ids474, @ids475, @ids476, @ids477, @ids478, @ids479, @ids480, @ids481, @ids482, @ids483, @ids484, @ids485, @ids486, @ids487, @ids488, @ids489, @ids490, @ids491, @ids492, @ids493, @ids494, @ids495, @ids496, @ids497, @ids498, @ids499, @ids500, @ids501, @ids502, @ids503, @ids504, @ids505, @ids506, @ids507, @ids508, @ids509, @ids510, @ids511, @ids512, @ids513, @ids514, @ids515, @ids516, @ids517, @ids518, @ids519, @ids520, @ids521, @ids522, @ids523, @ids524, @ids525, @ids526, @ids527, @ids528, @ids529, @ids530, @ids531, @ids532, @ids533, @ids534, @ids535, @ids536, @ids537, @ids538, @ids539, @ids540, @ids541, @ids542, @ids543, @ids544, @ids545, @ids546, @ids547, @ids548, @ids549, @ids550);
SELECT "s"."Id", "s"."AccountId", "s"."Body", "s"."Deleted", "s"."MessageId", "s"."ObservationId", "s"."PeerId", "s"."SentAt", "s"."SourceId", "s"."WorkspaceId"
FROM "SearchDocument" AS "s"
WHERE "s"."WorkspaceId" = @workspace AND "s"."AccountId" = @account AND "s"."MessageId" IN (@ids1, @ids2, @ids3, @ids4, @ids5, @ids6, @ids7, @ids8, @ids9, @ids10, @ids11, @ids12, @ids13, @ids14, @ids15, @ids16, @ids17, @ids18, @ids19, @ids20, @ids21, @ids22, @ids23, @ids24, @ids25, @ids26, @ids27, @ids28, @ids29, @ids30, @ids31, @ids32, @ids33, @ids34, @ids35, @ids36, @ids37, @ids38, @ids39, @ids40, @ids41, @ids42, @ids43, @ids44, @ids45, @ids46, @ids47, @ids48, @ids49, @ids50, @ids51, @ids52, @ids53, @ids54, @ids55, @ids56, @ids57, @ids58, @ids59, @ids60, @ids61, @ids62, @ids63, @ids64, @ids65, @ids66, @ids67, @ids68, @ids69, @ids70, @ids71, @ids72, @ids73, @ids74, @ids75, @ids76, @ids77, @ids78, @ids79, @ids80, @ids81, @ids82, @ids83, @ids84, @ids85, @ids86, @ids87, @ids88, @ids89, @ids90, @ids91, @ids92, @ids93, @ids94, @ids95, @ids96, @ids97, @ids98, @ids99, @ids100, @ids101, @ids102, @ids103, @ids104, @ids105, @ids106, @ids107, @ids108, @ids109, @ids110, @ids111, @ids112, @ids113, @ids114, @ids115, @ids116, @ids117, @ids118, @ids119, @ids120, @ids121, @ids122, @ids123, @ids124, @ids125, @ids126, @ids127, @ids128, @ids129, @ids130, @ids131, @ids132, @ids133, @ids134, @ids135, @ids136, @ids137, @ids138, @ids139, @ids140, @ids141, @ids142, @ids143, @ids144, @ids145, @ids146, @ids147, @ids148, @ids149, @ids150, @ids151, @ids152, @ids153, @ids154, @ids155, @ids156, @ids157, @ids158, @ids159, @ids160, @ids161, @ids162, @ids163, @ids164, @ids165, @ids166, @ids167, @ids168, @ids169, @ids170, @ids171, @ids172, @ids173, @ids174, @ids175, @ids176, @ids177, @ids178, @ids179, @ids180, @ids181, @ids182, @ids183, @ids184, @ids185, @ids186, @ids187, @ids188, @ids189, @ids190, @ids191, @ids192, @ids193, @ids194, @ids195, @ids196, @ids197, @ids198, @ids199, @ids200, @ids201, @ids202, @ids203, @ids204, @ids205, @ids206, @ids207, @ids208, @ids209, @ids210, @ids211, @ids212, @ids213, @ids214, @ids215, @ids216, @ids217, @ids218, @ids219, @ids220, @ids221, @ids222, @ids223, @ids224, @ids225, @ids226, @ids227, @ids228, @ids229, @ids230, @ids231, @ids232, @ids233, @ids234, @ids235, @ids236, @ids237, @ids238, @ids239, @ids240, @ids241, @ids242, @ids243, @ids244, @ids245, @ids246, @ids247, @ids248, @ids249, @ids250, @ids251, @ids252, @ids253, @ids254, @ids255, @ids256, @ids257, @ids258, @ids259, @ids260, @ids261, @ids262, @ids263, @ids264, @ids265, @ids266, @ids267, @ids268, @ids269, @ids270, @ids271, @ids272, @ids273, @ids274, @ids275, @ids276, @ids277, @ids278, @ids279, @ids280, @ids281, @ids282, @ids283, @ids284, @ids285, @ids286, @ids287, @ids288, @ids289, @ids290, @ids291, @ids292, @ids293, @ids294, @ids295, @ids296, @ids297, @ids298, @ids299, @ids300, @ids301, @ids302, @ids303, @ids304, @ids305, @ids306, @ids307, @ids308, @ids309, @ids310, @ids311, @ids312, @ids313, @ids314, @ids315, @ids316, @ids317, @ids318, @ids319, @ids320, @ids321, @ids322, @ids323, @ids324, @ids325, @ids326, @ids327, @ids328, @ids329, @ids330, @ids331, @ids332, @ids333, @ids334, @ids335, @ids336, @ids337, @ids338, @ids339, @ids340, @ids341, @ids342, @ids343, @ids344, @ids345, @ids346, @ids347, @ids348, @ids349, @ids350, @ids351, @ids352, @ids353, @ids354, @ids355, @ids356, @ids357, @ids358, @ids359, @ids360, @ids361, @ids362, @ids363, @ids364, @ids365, @ids366, @ids367, @ids368, @ids369, @ids370, @ids371, @ids372, @ids373, @ids374, @ids375, @ids376, @ids377, @ids378, @ids379, @ids380, @ids381, @ids382, @ids383, @ids384, @ids385, @ids386, @ids387, @ids388, @ids389, @ids390, @ids391, @ids392, @ids393, @ids394, @ids395, @ids396, @ids397, @ids398, @ids399, @ids400, @ids401, @ids402, @ids403, @ids404, @ids405, @ids406, @ids407, @ids408, @ids409, @ids410, @ids411, @ids412, @ids413, @ids414, @ids415, @ids416, @ids417, @ids418, @ids419, @ids420, @ids421, @ids422, @ids423, @ids424, @ids425, @ids426, @ids427, @ids428, @ids429, @ids430, @ids431, @ids432, @ids433, @ids434, @ids435, @ids436, @ids437, @ids438, @ids439, @ids440, @ids441, @ids442, @ids443, @ids444, @ids445, @ids446, @ids447, @ids448, @ids449, @ids450, @ids451, @ids452, @ids453, @ids454, @ids455, @ids456, @ids457, @ids458, @ids459, @ids460, @ids461, @ids462, @ids463, @ids464, @ids465, @ids466, @ids467, @ids468, @ids469, @ids470, @ids471, @ids472, @ids473, @ids474, @ids475, @ids476, @ids477, @ids478, @ids479, @ids480, @ids481, @ids482, @ids483, @ids484, @ids485, @ids486, @ids487, @ids488, @ids489, @ids490, @ids491, @ids492, @ids493, @ids494, @ids495, @ids496, @ids497, @ids498, @ids499, @ids500, @ids501, @ids502, @ids503, @ids504, @ids505, @ids506, @ids507, @ids508, @ids509, @ids510, @ids511, @ids512, @ids513, @ids514, @ids515, @ids516, @ids517, @ids518, @ids519, @ids520, @ids521, @ids522, @ids523, @ids524, @ids525, @ids526, @ids527, @ids528, @ids529, @ids530, @ids531, @ids532, @ids533, @ids534, @ids535, @ids536, @ids537, @ids538, @ids539, @ids540, @ids541, @ids542, @ids543, @ids544, @ids545, @ids546, @ids547, @ids548, @ids549, @ids550);
-- Executed 512 times
INSERT INTO "CurrentConversation" ("AccountId", "MessageId", "WorkspaceId", "ObservationId", "PeerId", "SentAt", "SourceId")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6);
-- Executed 512 times
INSERT INTO "SearchDocument" ("Id", "AccountId", "Body", "Deleted", "MessageId", "ObservationId", "PeerId", "SentAt", "SourceId", "WorkspaceId")
VALUES (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9);
INSERT INTO SearchDocumentIndex(SearchDocumentIndex) VALUES ('rebuild');
INSERT INTO PeerNameIndex(PeerNameIndex) VALUES ('rebuild');
COMMIT;
