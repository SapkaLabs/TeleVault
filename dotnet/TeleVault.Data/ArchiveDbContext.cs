using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TeleVault.Worker.Storage;
using TeleVault.Contracts;

namespace TeleVault.Data;

internal sealed class ArchiveDbContext(DbContextOptions<ArchiveDbContext> options) : DbContext(options)
{
    internal static readonly WorkspaceId LocalWorkspace = new(1);
    internal static readonly ApplicationUserId LocalUser = new(1);

    internal IQueryable<TEntity> InWorkspace<TEntity>(WorkspaceId workspace) where TEntity : class, IWorkspaceRow
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workspace.Value);
        return Set<TEntity>().Where(row => EF.Property<WorkspaceId>(row, nameof(row.WorkspaceId)) == workspace);
    }

    internal IQueryable<TEntity> InAccount<TEntity>(AccountArchive scope) where TEntity : class, IAccountRow
    {
        ArgumentNullException.ThrowIfNull(scope);
        var account = new TelegramAccountId(scope.AccountId);
        return InWorkspace<TEntity>(new(scope.WorkspaceId))
            .Where(row => EF.Property<TelegramAccountId>(row, nameof(row.AccountId)) == account);
    }

    internal TKey NextId<TKey>() => throw new NotSupportedException();

    private ArchiveStore? _store;
    internal long AllocateId()
    {
        _store ??= Set<ArchiveStore>().Single(row => row.Id == 1);
        return _store.LastId = checked(_store.LastId + 1);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        foreach (var entry in ChangeTracker.Entries())
            if (entry.State is EntityState.Modified or EntityState.Deleted &&
                entry.Entity is MessageObservationRow or ObservationResolution or MediaRevision or SecurityAuditEvent or
                    ArchivedPollSnapshot or ArchivedReactionSnapshot or ArchivedTranscript or ArchivedPin or ArchivedForumTopic or
                    ArchivedPeerProfile or ArchivedPeerPhoto or GroupProfileChange)
                throw new InvalidOperationException("Captured history and audit evidence are append-only.");

        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder model)
    {
        Key<Workspace>(model);
        Key<ApplicationUser>(model);
        Key<TelegramAccount>(model);
        Key<TelegramUserIdentity>(model);
        Key<Peer>(model);
        Key<SourcePeerIdentity>(model);
        Key<Message>(model);
        Key<SourceMessageIdentity>(model);
        Key<SourceMediaIdentity>(model);
        Key<SourceStreamIdentity>(model);
        Key<MessageObservationRow>(model);
        Key<Blob>(model);
        Key<CaptureBatch>(model);
        Key<SourceCheckpoint>(model);
        Key<ArchiveJob>(model);
        Key<JobAttempt>(model);
        Key<BrowserNotification>(model);
        Key<SecurityAuditEvent>(model);
        Key<CapturePolicyRevision>(model);
        Key<AccountControl>(model);
        Key<OwnershipTerm>(model);
        Key<CoverageInterval>(model);
        Key<SearchDocument>(model);
        Key<PeerSearchDocument>(model);
        Key<ObservationResolution>(model);
        Token<CaptureBatch>(model);
        Token<TelegramRegistration>(model);
        Token<TelegramSession>(model);
        Token<JobAttempt>(model);
        Token<BrowserStream>(model);
        model.Properties<MediaRevisionId>().HaveConversion<MediaRevisionConversion>();
        model.Properties<ArchiveIdentity>().HaveConversion<ArchiveIdentityConversion>();
        model.Properties<MediaObjectKey>().HaveConversion<StorageKeyConversion>();
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<ArchiveStore>().HasKey(row => row.Id);
        model.Entity<Workspace>().HasData(new Workspace { Id = LocalWorkspace });
        model.Entity<ApplicationUser>().HasData(new ApplicationUser { Id = LocalUser });
        model.Entity<ApplicationUser>().HasIndex(row => row.LocalReaderName).IsUnique();
        model.Entity<WorkspaceMembership>(b =>
        {
            b.HasKey(row => new { row.WorkspaceId, row.UserId });
            b.HasOne<Workspace>().WithMany().HasForeignKey(row => row.WorkspaceId);
            b.HasOne<ApplicationUser>().WithMany().HasForeignKey(row => row.UserId);
            b.HasData(new WorkspaceMembership { WorkspaceId = LocalWorkspace, UserId = LocalUser, Active = true, Role = WorkspaceRole.Owner });
        });
        model.Entity<ArchiveMcpSettings>(settings =>
        {
            settings.HasKey(row => new { row.WorkspaceId, row.OwnerId });
            settings.HasIndex(row => row.TokenDigest).IsUnique();
            settings.HasOne<WorkspaceMembership>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, UserId = row.OwnerId });
        });
        model.Entity<NamedArchiveSource>(source =>
        {
            source.HasKey(row => new { row.WorkspaceId, row.OwnerId, row.Id });
            source.HasIndex(row => new { row.WorkspaceId, row.OwnerId, row.NormalizedName }).IsUnique();
            source.HasOne<WorkspaceMembership>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, UserId = row.OwnerId });
        });
        model.Entity<ArchiveSourceChat>(chat =>
        {
            chat.HasKey(row => new { row.WorkspaceId, row.OwnerId, row.SourceId, row.AccountId, row.PeerId });
            chat.HasOne<NamedArchiveSource>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, row.OwnerId, Id = row.SourceId });
            chat.HasOne<Peer>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.PeerId });
        });
        model.Entity<ArchiveTopic>().HasKey(row => new { row.WorkspaceId, row.OwnerId, row.Id });
        model.Entity<ArchiveTopic>().HasOne<WorkspaceMembership>().WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, UserId = row.OwnerId });
        model.Entity<TelegramAccount>(b =>
        {
            b.HasKey(row => new { row.WorkspaceId, row.AccountId });
            b.HasOne<Workspace>().WithMany().HasForeignKey(row => row.WorkspaceId);
            b.HasIndex(row => row.ActiveTelegramUserId).IsUnique();
            b.HasIndex(row => new { row.WorkspaceId, row.SortName, row.AccountId });
        });
        Scoped<TelegramAccountGrant>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.UserId });
        Scoped<ArchiveErasureFile>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.StorageKey });
        Scoped<OwnMessageCleanupRow>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.Id });
        model.Entity<OwnMessageCleanupRow>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.HoldsCapture });
        model.Entity<TelegramAccountGrant>().HasOne<WorkspaceMembership>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.UserId });
        model.Entity<TelegramChatGrant>(grant =>
        {
            grant.HasKey(row => new { row.WorkspaceId, row.UserId, row.AccountId, row.PeerId });
            grant.HasOne<WorkspaceMembership>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.UserId });
            grant.HasOne<Peer>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.PeerId });
        });
        Scoped<ReaderChangeSettings>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.UserId });
        model.Entity<ReaderChangeSettings>().HasOne<WorkspaceMembership>().WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.UserId });
        WorkspaceRow<SecurityAuditEvent>(model).HasKey(row => new { row.WorkspaceId, row.Id });
        model.Entity<SecurityAuditEvent>().HasOne<WorkspaceMembership>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.ActorId });
        model.Entity<SecurityAuditEvent>().HasOne<TelegramAccount>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId });
        WorkspaceRow<TelegramRegistration>(model).HasKey(row => row.WorkspaceId);

        model.Entity<TelegramSession>(b =>
        {
            b.HasKey(row => new { row.WorkspaceId, row.AccountId });
            b.HasOne<TelegramAccount>().WithOne(row => row.Session)
                .HasForeignKey<TelegramSession>(row => new { row.WorkspaceId, row.AccountId });
        });
        model.Entity<AccountControl>(b =>
        {
            b.HasKey(row => new { row.WorkspaceId, row.AccountId });
            b.HasOne<TelegramAccount>().WithOne(row => row.Control)
                .HasForeignKey<AccountControl>(row => new { row.WorkspaceId, row.AccountId });
        });
        model.Entity<CapturePolicy>(b =>
        {
            b.HasKey(row => new { row.WorkspaceId, row.AccountId });
            b.HasOne<TelegramAccount>().WithOne(row => row.Policy)
                .HasForeignKey<CapturePolicy>(row => new { row.WorkspaceId, row.AccountId });
        });
        Scoped<Peer>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.Id });
        model.Entity<AccountControl>().Property(row => row.HasKnownCaptureGap).HasDefaultValue(false);
        model.Entity<Peer>().Property(row => row.InitialBackfillComplete).HasDefaultValue(false);
        model.Entity<Peer>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.Kind, row.SourceId }).IsUnique();
        model.Entity<Peer>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.Selected, row.Id });
        model.Entity<Peer>().HasIndex(row => row.SearchId).IsUnique(); // FTS5 rowid
        Scoped<TelegramPeerAlias>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.Name, row.PeerId });
        model.Entity<TelegramPeerAlias>().HasOne<Peer>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.PeerId });
        Scoped<TelegramChatFolder>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.Id });
        Scoped<TelegramChatFolderMember>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.FolderId, row.PeerId });
        model.Entity<TelegramChatFolderMember>().HasOne<TelegramChatFolder>().WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.FolderId });
        model.Entity<TelegramChatFolderMember>().HasOne<Peer>().WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.PeerId });
        Scoped<ChatMigration>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.PredecessorId });
        model.Entity<ChatMigration>().HasOne(row => row.Predecessor).WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.PredecessorId });
        model.Entity<ChatMigration>().HasOne(row => row.Successor).WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.SuccessorId });
        model.Entity<ChatMigration>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.SuccessorId }).IsUnique();
        Scoped<SourceCheckpoint>(model).HasKey(row => new { row.WorkspaceId, row.AccountId });
        Scoped<CoverageInterval>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.Id });
        model.Entity<CoverageInterval>().HasOne<CaptureBatch>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.BatchId });
        model.Entity<CoverageInterval>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.Reason, row.Id });
        Scoped<CapturePolicyRevision>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.Revision });
        Scoped<CaptureSelection>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.Revision, row.PeerId });
        model.Entity<CaptureSelection>().HasOne<CapturePolicyRevision>().WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.Revision });
        model.Entity<CaptureSelection>().HasOne<Peer>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.PeerId });
        model.Entity<CaptureSelection>().HasOne<Peer>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.InheritedFrom });

        Scoped<Message>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.Id });
        model.Entity<Message>().HasOne<Peer>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.PeerId });
        model.Entity<Message>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.PeerId, row.SourceId }).IsUnique();
        model.Entity<Message>().HasIndex(row => new { row.WorkspaceId, row.ReaderLink }).IsUnique().HasFilter("\"ReaderLink\" IS NOT NULL");
        Scoped<CaptureBatch>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.Id });
        model.Entity<CaptureBatch>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.Delivery }).IsUnique();
        model.Entity<CaptureBatch>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.Receipt }).IsUnique();
        model.Entity<CaptureBatch>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.ObservedAt, row.Id });
        Scoped<CaptureInputRow>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.BatchId, row.Ordinal });
        model.Entity<CaptureInputRow>().HasOne<CaptureBatch>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.BatchId });
        model.Entity<CaptureInputRow>().HasOne<MessageObservationRow>().WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.RepeatedObservationId });
        Scoped<MessageObservationRow>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.Id });
        model.Entity<MessageObservationRow>().HasIndex(row => new { row.WorkspaceId, row.Id });
        model.Entity<MessageObservationRow>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.PollId });
        model.Entity<MessageObservationRow>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.BatchId, row.Id })
            .HasFilter("Deleted = 1 OR EditedAt IS NOT NULL");
        Scoped<ArchivedPollSnapshot>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.PollId, row.BatchId, row.Ordinal });
        model.Entity<ArchivedPollSnapshot>().HasOne(row => row.Batch).WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.BatchId });
        Scoped<ArchivedReactionSnapshot>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.PeerId, row.SourceId, row.BatchId, row.Ordinal });
        model.Entity<ArchivedReactionSnapshot>().HasOne<Peer>().WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.PeerId });
        model.Entity<ArchivedReactionSnapshot>().HasOne(row => row.Batch).WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.BatchId });
        Scoped<ArchivedPin>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.Id });
        model.Entity<ArchivedPin>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.PeerId, row.SourceId, row.Id });
        model.Entity<ArchivedPin>().HasOne<Peer>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.PeerId });
        model.Entity<ArchivedPin>().HasOne(row => row.Batch).WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.BatchId });
        Scoped<ArchivedForumTopic>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.Id });
        model.Entity<ArchivedForumTopic>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.PeerId, row.Topic, row.Id });
        model.Entity<ArchivedForumTopic>().HasOne<Peer>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.PeerId });
        model.Entity<ArchivedForumTopic>().HasOne<CaptureBatch>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.BatchId });
        Scoped<ArchivedPeerProfile>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.PeerId, row.Id });
        model.Entity<ArchivedPeerProfile>().HasOne<Peer>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.PeerId });
        Scoped<GroupProfile>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.GroupId, row.UserId });
        model.Entity<GroupProfile>().HasOne<Peer>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.GroupId });
        Scoped<GroupRosterState>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.GroupId });
        model.Entity<GroupRosterState>().HasOne<Peer>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.GroupId });
        Scoped<GroupProfileChange>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.GroupId, row.UserId, row.Id });
        model.Entity<GroupProfileChange>().HasOne<GroupProfile>().WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.GroupId, row.UserId });
        Scoped<ArchivedPeerPhoto>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.PeerId, row.Id });
        model.Entity<ArchivedPeerPhoto>().HasOne<Peer>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.PeerId });
        model.Entity<ArchivedPeerPhoto>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.PeerId, row.SourcePhoto, row.Id });
        model.Entity<MessageObservationRow>().HasOne(row => row.Message).WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.MessageId });
        model.Entity<MessageObservationRow>().HasOne(row => row.Batch).WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.BatchId });
        model.Entity<MessageObservationRow>().HasOne<CaptureInputRow>().WithOne()
            .HasForeignKey<MessageObservationRow>(row => new { row.WorkspaceId, row.AccountId, row.BatchId, row.Ordinal });
        model.Entity<MessageObservationRow>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.MessageId, row.Id });
        model.Entity<MessageObservationRow>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.MessageId, row.StreamKind, row.StreamId, row.Pts });
        Scoped<ObservationResolution>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.ObservationId, row.Id });
        model.Entity<ObservationResolution>().HasOne<MessageObservationRow>().WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.ObservationId });

        Scoped<CurrentConversation>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.MessageId });
        model.Entity<CurrentConversation>().HasOne<Message>().WithOne(row => row.Current)
            .HasForeignKey<CurrentConversation>(row => new { row.WorkspaceId, row.AccountId, row.MessageId });
        model.Entity<CurrentConversation>().HasOne(row => row.Observation).WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.ObservationId });
        model.Entity<CurrentConversation>().HasOne<Peer>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.PeerId });
        model.Entity<CurrentConversation>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.PeerId, row.SourceId });
        model.Entity<CurrentConversation>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.PeerId, row.TopicId, row.SourceId });
        model.Entity<CurrentConversation>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.PeerId, row.SentAt });
        Scoped<SearchDocument>(model).HasKey(row => row.Id);
        model.Entity<SearchDocument>().HasOne<Message>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.MessageId });
        model.Entity<SearchDocument>().HasOne<Peer>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.PeerId });
        model.Entity<SearchDocument>().HasOne<MessageObservationRow>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.ObservationId });
        model.Entity<SearchDocument>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.MessageId }).IsUnique();
        model.Entity<SearchDocument>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.PeerId, row.Id });

        Scoped<MediaRevision>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.Id });
        model.Entity<MediaRevision>().HasOne(row => row.Observation).WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.ObservationId });
        model.Entity<MediaRevision>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.ObservationId, row.Position }).IsUnique();
        model.Entity<MediaRevision>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.Kind, row.SourceId })
            .HasFilter("\"Kind\" = 4");
        Scoped<ArchivedTranscript>(model).HasKey(row => row.Id);
        model.Entity<ArchivedTranscript>().HasOne(row => row.Media).WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.MediaId });
        model.Entity<ArchivedTranscript>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.MediaId, row.Id });
        model.Entity<ArchivedTranscript>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.MediaId, row.Delivery }).IsUnique();
        model.Entity<ArchivedTranscript>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.Id });
        model.Entity<ArchivedTranscript>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.ObservedAt, row.Id }).HasFilter("State = 1");
        Scoped<ArchivedCompressedCopy>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.MediaId });
        model.Entity<ArchivedCompressedCopy>().HasOne<MediaRevision>().WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.MediaId });
        Scoped<Blob>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.Id });
        model.Entity<Blob>().HasIndex(row => row.StorageKey).IsUnique();
        model.Entity<Blob>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.ContentLength, row.ContentSha256, row.Canonical }).IsUnique();
        model.Entity<Blob>().HasIndex(row => new { row.Retired, row.Id });
        model.Entity<Blob>().Property(row => row.Retired).HasDefaultValue(false);
        // The retry pass only visits the small set of files the startup scan could not finish.
        model.Entity<Blob>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.Id }, "IX_Blob_OriginalConsolidationDeferred")
            .HasFilter("OriginalConsolidationDeferred");
        model.Entity<Blob>().Property(row => row.OriginalConsolidationDeferred).HasDefaultValue(false);
        model.Entity<Blob>().Property(row => row.VerificationRevision).HasDefaultValue(0L);
        Scoped<MediaAcquisition>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.MediaId });
        model.Entity<MediaAcquisition>().HasOne<MediaRevision>().WithOne(row => row.Acquisition)
            .HasForeignKey<MediaAcquisition>(row => new { row.WorkspaceId, row.AccountId, row.MediaId });
        model.Entity<MediaAcquisition>().HasOne(row => row.Blob).WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.BlobId });
        // Original identity stays stable after the transient job is removed.
        model.Entity<MediaAcquisition>().HasIndex(row => new { row.WorkspaceId, row.JobId }).IsUnique();
        model.Entity<MediaAcquisition>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.Outcome, row.WaitingPeerId, row.MediaId })
            .HasDatabaseName("IX_MediaAcquisition_AccessWait");
        model.Entity<MediaAcquisition>().Property(row => row.SourceFailures).HasDefaultValue(0);
        model.Entity<MediaAcquisition>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.Received, row.BlobId })
            .HasDatabaseName("IX_MediaAcquisition_DuplicateCandidates").HasFilter("Phase = 5 AND Damaged = 0");
        Scoped<VerifiedChunk>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.BlobId, row.Offset });
        model.Entity<VerifiedChunk>().HasOne<Blob>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.BlobId });

        model.Entity<ArchiveJob>(b =>
        {
            b.HasKey(row => new { row.WorkspaceId, row.AccountId, row.Id });
            b.HasOne(row => row.Account).WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId });
            b.HasOne(row => row.Peer).WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.PeerId });
            b.HasOne(row => row.Media).WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.MediaId });
            b.HasIndex(row => new { row.WorkspaceId, row.Id }).IsUnique();
            b.HasIndex(row => new { row.WorkspaceId, row.AccountId, row.Kind, row.Target }).IsUnique();
            b.HasIndex(row => new { row.WorkspaceId, row.AccountId, row.Status, row.Kind, row.EligibleAt, row.Id });
            b.HasIndex(row => row.Status); // Installation-wide running-job limit
        });
        Scoped<BackfillCursor>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.JobId });
        model.Entity<BackfillCursor>().HasOne<ArchiveJob>().WithOne(row => row.Cursor)
            .HasForeignKey<BackfillCursor>(row => new { row.WorkspaceId, row.AccountId, row.JobId });
        Scoped<DetailRecoveryRun>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.JobId });
        model.Entity<DetailRecoveryRun>().HasOne(row => row.Job).WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.JobId });
        Scoped<DetailRecoveryTarget>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.JobId, row.ObservationId });
        model.Entity<DetailRecoveryTarget>().HasOne<DetailRecoveryRun>().WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.JobId });
        model.Entity<DetailRecoveryTarget>().HasOne(row => row.Observation).WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.ObservationId });
        model.Entity<DetailRecoveryTarget>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.ObservationId, row.Outcome });
        Scoped<JobAttempt>(model).HasKey(row => new { row.WorkspaceId, row.AccountId, row.JobId, row.Id });
        model.Entity<JobAttempt>().HasOne<ArchiveJob>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.JobId });
        model.Entity<JobAttempt>().HasIndex(row => new { row.WorkspaceId, row.AccountId, row.JobId }).IsUnique().HasFilter("\"Result\" IS NULL");

        var browserStream = WorkspaceRow<BrowserStream>(model);
        browserStream.HasKey(row => row.WorkspaceId);
        browserStream.HasData(new BrowserStream { WorkspaceId = LocalWorkspace, Epoch = new(new Guid("26ffd229-cdba-4cf5-a496-359f0617af8b")) });
        WorkspaceRow<BrowserNotification>(model).HasKey(row => new { row.WorkspaceId, row.Id });
        model.Entity<BrowserNotification>().HasOne<TelegramAccount>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId });
        model.Entity<BrowserNotification>().HasIndex(row => new { row.WorkspaceId, row.CommittedAt, row.Id });
        model.Entity<BrowserNotification>().Property(row => row.AffectsAllChats).HasDefaultValue(false);
        var browserChats = Scoped<BrowserNotificationChat>(model);
        browserChats.HasKey(row => new { row.WorkspaceId, row.NotificationId, row.AccountId, row.PeerId });
        browserChats.HasOne<Peer>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.PeerId });
        WorkspaceRow<ReaderSettings>(model).HasKey(row => new { row.WorkspaceId, row.UserId });
        WorkspaceRow<ReaderPersonalSettings>(model).HasKey(row => new { row.WorkspaceId, row.UserId });
        model.Entity<ReaderPersonalSettings>().Property(row => row.StatisticsMenuHidden).HasDefaultValue(false);
        model.Entity<ReaderPersonalSettings>().Property(row => row.StatisticsRefreshMinutes).HasDefaultValue(0);
        model.Entity<ReaderPersonalSettings>().HasOne<WorkspaceMembership>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.UserId });
        model.Entity<ReaderSettings>().HasOne<WorkspaceMembership>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.UserId });
        model.Entity<ReaderSettings>().HasOne<TelegramAccount>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId });
        model.Entity<ReaderSettings>().HasOne<Peer>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId, row.PeerId });

        foreach (var entity in model.Model.GetEntityTypes())
        {
            entity.SetTableName(entity.ClrType.Name);
            foreach (var foreign in entity.GetForeignKeys())
                foreign.DeleteBehavior = DeleteBehavior.Restrict;
            foreach (var property in entity.FindPrimaryKey()!.Properties)
                property.ValueGenerated = ValueGenerated.Never;
        }

        // Chat scopes are part of the bounded replay log and expire with their notification.
        browserChats.HasOne<BrowserNotification>().WithMany()
            .HasForeignKey(row => new { row.WorkspaceId, row.NotificationId }).OnDelete(DeleteBehavior.Cascade);
    }

    private static EntityTypeBuilder<T> Scoped<T>(ModelBuilder model) where T : class, IAccountRow
    {
        var entity = model.Entity<T>();
        entity.HasOne<TelegramAccount>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.AccountId });
        return entity;
    }

    private static EntityTypeBuilder<T> WorkspaceRow<T>(ModelBuilder model) where T : class, IWorkspaceRow
    {
        var entity = model.Entity<T>();
        entity.HasOne<Workspace>().WithMany().HasForeignKey(row => row.WorkspaceId);
        return entity;
    }

    private static void Key<T>(ModelConfigurationBuilder model) =>
        model.Properties<ArchiveKey<T>>().HaveConversion<KeyConversion<T>>();

    private static void Token<T>(ModelConfigurationBuilder model) =>
        model.Properties<ArchiveToken<T>>().HaveConversion<TokenConversion<T>>();

    private sealed class KeyConversion<T>() : ValueConverter<ArchiveKey<T>, long>(key => key.Value, value => new(value));
    private sealed class TokenConversion<T>() : ValueConverter<ArchiveToken<T>, Guid>(key => key.Value, value => new(value));
    private sealed class MediaRevisionConversion() : ValueConverter<MediaRevisionId, long>(key => key.Value, value => new(value));
    private sealed class ArchiveIdentityConversion() : ValueConverter<ArchiveIdentity, string>(key => key.Value, value => new(value));
    private sealed class StorageKeyConversion() : ValueConverter<MediaObjectKey, string>(key => key.Value, value => new(value));
}
