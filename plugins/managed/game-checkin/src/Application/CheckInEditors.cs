namespace NexusPipeline.Extensions.GameCheckIn;

internal sealed class CheckInEditors : IDisposable
{
    private readonly Dictionary<string, CredentialEditor> editors = new(StringComparer.Ordinal);
    private bool disposed;
    internal CredentialEditor Add(CheckInClient client, Guid? taskId, long revision, IReadOnlyDictionary<string, SavedCredentialField> saved)
    {
        lock (editors)
        {
            ObjectDisposedException.ThrowIf(disposed, this); client.Require();
            RemoveExpired();
            if (editors.Count >= 256) throw new CheckInFailure("credential_editor_limit");
            var editor = new CredentialEditor(client, taskId, revision, saved);
            editors.Add(editor.Id, editor); return editor;
        }
    }
    internal CredentialEditor Get(CheckInClient client, string id)
    {
        lock (editors)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!editors.TryGetValue(id, out var editor)) throw new CheckInFailure("credential_editor_expired");
            _ = editor.View(client); return editor;
        }
    }
    internal void Close(CheckInClient client, string id)
    {
        lock (editors)
        {
            if (!editors.TryGetValue(id, out var editor)) return;
            _ = editor.View(client); editors.Remove(id); editor.Dispose();
        }
    }
    internal void RemoveCommitted(string id)
    { lock (editors) { if (editors.Remove(id, out var editor)) editor.Dispose(); } }
    private void RemoveExpired()
    {
        foreach (var (id, editor) in editors.ToArray())
        {
            if (editor.CanPrune) { editors.Remove(id); editor.Dispose(); }
        }
    }
    public void Dispose()
    {
        lock (editors)
        { if (disposed) return; disposed = true; foreach (var editor in editors.Values) editor.Dispose(); editors.Clear(); }
    }
}

internal static class CheckInCancellation
{
    internal static void Stop(CancellationTokenSource cancellation)
    {
        try { cancellation.Cancel(); }
        // One failing callback must not retain other clients' credential drafts or login sessions.
        catch (AggregateException) { }
        finally { cancellation.Dispose(); }
    }
}

internal sealed record CheckInRevealed(string Value, double RemainingSeconds)
{ public override string ToString() => "[revealed check-in credential]"; }
internal sealed class CheckInCredentials(ICheckInPersistence persistence, CheckInEditors editors, CredentialRevealGrants grants)
{
    internal bool IsConfirmed(CheckInClient client, string editorId)
    { _ = editors.Get(client, editorId); return grants.IsConfirmed(client); }
    internal void Confirm(CheckInClient client, string editorId)
    { _ = editors.Get(client, editorId); grants.Confirm(client); }
    internal async ValueTask<CheckInRevealed> RevealAsync(CheckInClient client, string editorId, string platform, CancellationToken cancellationToken)
    {
        var editor = editors.Get(client, editorId); var remaining = grants.RemainingSeconds(client);
        var view = editor.View(client);
        if (!view.Fields.TryGetValue(platform, out var metadata)) throw new CheckInFailure("credential_platform_invalid");
        using var candidate = editor.Candidate(client, platform, metadata.FieldGeneration);
        if (candidate is not null) return Reveal(candidate, remaining);
        if (editor.TaskId is not { } taskId) throw new CheckInFailure("credential_not_configured");
        var snapshot = await persistence.ReadTasksAsync(cancellationToken);
        if (!snapshot.Store.Tasks.Any(task => task.Id == taskId)) throw new CheckInFailure("checkin_task_not_found");
        using var saved = await persistence.ReadCredentialAsync(taskId, platform, cancellationToken);
        if (saved.Error is { } error) throw new CheckInFailure(error);
        if (saved.Material is null) throw new CheckInFailure("credential_not_configured");
        remaining = grants.RemainingSeconds(client); _ = editor.View(client);
        return Reveal(saved.Material, remaining);
    }
    private static CheckInRevealed Reveal(CredentialMaterial material, double remaining)
    {
        string? value = null; material.Use(characters => value = characters.ToString());
        return new(value!, remaining);
    }
}
