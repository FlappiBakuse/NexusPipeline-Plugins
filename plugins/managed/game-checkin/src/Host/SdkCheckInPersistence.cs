using System.Text;
using System.Text.Json;
using NexusPipeline.Extensibility.Secrets;
using NexusPipeline.Extensibility.State;

namespace NexusPipeline.Extensions.GameCheckIn;

internal sealed class SdkCheckInPersistence(IExtensionDocuments documents, IExtensionSecretPort secrets, ISecretDocuments atomic) : ICheckInPersistence
{
    public async ValueTask<CheckInTaskSnapshot> ReadTasksAsync(CancellationToken cancellationToken)
    {
        var document = await documents.ReadAsync("tasks", cancellationToken);
        if (document is null) return new(0, new());
        var store = CheckInJson.Read<CheckInTaskStore>(document.Json);
        if (store.FormatVersion != 1) throw new CheckInFailure("checkin_store_unsupported");
        return new(document.Revision, store);
    }
    public async ValueTask<CheckInCredentialRead> ReadCredentialAsync(Guid taskId, string platform, CancellationToken cancellationToken)
    {
        _ = CheckInCatalog.Platform(platform);
        var (content, secretId, revision) = await secrets.ReadVersionedAsync(taskId, platform, cancellationToken);
        using var draft = content;
        if (secretId is null) return new(revision, false, null, Error: null);
        if (draft is null) return new(revision, true, null, "credential_unavailable");
        CredentialMaterial? material = null; string? error = null;
        draft.Use(value =>
        {
            try
            {
                material = CredentialMaterial.Decode(value);
                if (material.Web is not null && material.Web.Platform != platform)
                { material.Dispose(); material = null; error = "credential_format_unsupported"; }
            }
            catch (Exception failure) when (failure is CheckInFailure or JsonException or InvalidOperationException)
            { error = "credential_format_unsupported"; }
        });
        return new(revision, true, material, error);
    }
    public async ValueTask<CheckInPublication> PublishAsync(Guid operationId, long expectedDocumentRevision, ReadOnlyMemory<byte> document,
        Guid? secretSubjectId, IReadOnlyList<CredentialMutation> changes, CancellationToken cancellationToken)
    {
        if (changes.Count > 6 || changes.Select(change => change.Platform).Distinct(StringComparer.Ordinal).Count() != changes.Count ||
            changes.Count > 0 && (secretSubjectId is null || secretSubjectId == Guid.Empty)) throw new CheckInFailure("credential_publication_invalid");
        var edits = new List<DocumentSecretEdit>();
        try
        {
            foreach (var mutation in changes)
            {
                _ = CheckInCatalog.Platform(mutation.Platform);
                var change = ConvertChange(mutation);
                edits.Add(new(secretSubjectId!.Value, mutation.Platform, mutation.ExpectedRevision, change));
            }
        }
        catch { foreach (var edit in edits) edit.Change.Dispose(); throw; }
        try
        {
            var committed = await atomic.WriteAsync(operationId, "tasks", expectedDocumentRevision, document, edits, cancellationToken);
            return new(committed.OperationId, committed.Revision, committed.IsNew, committed.Sha256);
        }
        catch (InvalidOperationException error) when (error.Message == "secret_revision_conflict")
        { throw new CheckInFailure("credential_saved_conflict"); }
        catch (InvalidOperationException error) when (error.Message == "extension_document_revision_conflict")
        { throw new CheckInFailure("checkin_configuration_conflict"); }
    }
    public async ValueTask<CheckInPublication?> ReadPublicationAsync(Guid operationId, CancellationToken cancellationToken)
    {
        var commit = await atomic.ReadCommitAsync(operationId, cancellationToken);
        return commit is null ? null : new(commit.OperationId, commit.Revision, commit.IsNew, commit.Sha256);
    }
    public async ValueTask<CheckInRecentRunSnapshot> ReadRunAsync(Guid taskId, CancellationToken cancellationToken)
    {
        var document = await documents.ReadAsync(RunName(taskId), cancellationToken);
        if (document is null) return new(0, null);
        var history = CheckInJson.Read<CheckInRunDocument>(document.Json).Validate();
        return new(document.Revision, history.Run, history.PreviousRuns);
    }
    public async ValueTask<long> WriteRunAsync(Guid operationId, Guid taskId, long expectedRevision, CheckInRun run, CancellationToken cancellationToken)
    {
        var document = new CheckInRunDocument { Run = run }.Validate();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, CheckInJson.Options);
        var commit = await documents.WriteAsync(operationId, RunName(taskId), expectedRevision, bytes, cancellationToken);
        return commit.Revision;
    }
    private static SecretChange ConvertChange(CredentialMutation mutation)
    {
        if (mutation.ExpectedRevision < 0 || mutation.Action is not ("keep" or "set" or "clear") ||
            (mutation.Action == "set") != (mutation.Material is not null)) throw new CheckInFailure("credential_publication_invalid");
        if (mutation.Action == "keep") return SecretChange.Keep();
        if (mutation.Action == "clear") return SecretChange.Clear();
        var bytes = mutation.Material!.Encode(); char[]? characters = null;
        try { characters = Encoding.UTF8.GetChars(bytes); return SecretChange.Set(new SecretDraft(characters)); }
        finally { Array.Clear(bytes); if (characters is not null) Array.Clear(characters); }
    }
    internal static string RunName(Guid taskId)
    { if (taskId == Guid.Empty) throw new CheckInFailure("checkin_task_not_found"); return "run-" + taskId.ToString("N"); }
}

internal static class SdkCheckInIdentity
{
    internal static bool CanRotate(string field, SecretDraft before, SecretDraft after)
    {
        char[]? previous = null; var allowed = false;
        try
        {
            before.Use(value => previous = value.ToArray());
            after.Use(value => allowed = CredentialIdentity.CanRotate(field, previous!, value));
            return allowed;
        }
        finally { if (previous is not null) Array.Clear(previous); }
    }
    internal static SecretDraft Project(string field, SecretDraft actualStoredMaterial)
    {
        char[]? projected = null;
        try
        {
            actualStoredMaterial.Use(value => projected = CredentialIdentity.Project(field, value));
            return new SecretDraft(projected!);
        }
        finally { if (projected is not null) Array.Clear(projected); }
    }
}
