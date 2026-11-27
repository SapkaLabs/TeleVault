-- TeleVault SQLite archive schema v2
-- Generated from the TeleVault.Data.Sqlite EF Core migrations. Apply to an empty database for inspection.
-- The application initializes archive identity, the store.id marker, and the browser stream epoch.

PRAGMA foreign_keys = ON;

CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    "MigrationId" TEXT NOT NULL CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY,
    "ProductVersion" TEXT NOT NULL
);

BEGIN TRANSACTION;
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
SELECT changes();


INSERT INTO "Workspace" ("Id")
VALUES (1);
SELECT changes();


INSERT INTO "BrowserStream" ("WorkspaceId", "Epoch", "Floor", "HighWater")
VALUES (1, '26FFD229-CDBA-4CF5-A496-359F0617AF8B', 0, 0);
SELECT changes();


INSERT INTO "WorkspaceMembership" ("UserId", "WorkspaceId", "Active", "Revision", "Role")
VALUES (1, 1, 1, 0, 1);
SELECT changes();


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

PRAGMA application_id = 1414938949; PRAGMA user_version = 1;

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

COMMIT;

BEGIN TRANSACTION;
ALTER TABLE "ApplicationUser" ADD "PasswordHash" TEXT NULL;

ALTER TABLE "ApplicationUser" ADD "RecoveryHashes" TEXT NULL;

PRAGMA user_version = 2;

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261124153656_LocalAdministrator', '11.0.0');

COMMIT;
