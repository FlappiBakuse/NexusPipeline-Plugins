using System.Text.Json;
using NexusPipeline.Extensions.GameCheckIn;

var cases = new List<object>();
try
{
    using var backend = new PersistencePorts();
    var persistence = new SdkCheckInPersistence(backend, backend, backend);
    var taskOne = Guid.NewGuid();
    var taskTwo = Guid.NewGuid();
    var document = CheckInJson.Bytes(new CheckInTaskStore());
    using var first = new CredentialMaterial("fixture-one", "manual", null, null);
    using var second = new CredentialMaterial("fixture-two", "manual", null, null);
    await persistence.PublishAsync(Guid.NewGuid(), 0, document, taskOne, [new("kuro", 0, "set", first)], default);
    await persistence.PublishAsync(Guid.NewGuid(), 1, document, taskTwo, [new("kuro", 0, "set", second)], default);
    await Read(taskOne, "fixture-one", 1);
    await Read(taskTwo, "fixture-two", 1);
    await persistence.PublishAsync(Guid.NewGuid(), 2, document, taskOne, [new("kuro", 1, "clear", null)], default);
    using var cleared = await persistence.ReadCredentialAsync(taskOne, "kuro", default);
    if (cleared.Configured || cleared.Revision != 2) throw new InvalidOperationException("Task credential was not cleared");
    await Read(taskTwo, "fixture-two", 1);
    cases.Add(new { name = "atomic-per-task-credential-save-read-clear", status = "PASS" });

    async Task Read(Guid task, string expected, long revision)
    {
        using var stored = await persistence.ReadCredentialAsync(task, "kuro", default);
        if (!stored.Configured || stored.Revision != revision || stored.Material is null)
            throw new InvalidOperationException("Task credential revision does not match");
        stored.Material.Use(value => {
            if (!value.SequenceEqual(expected)) throw new InvalidOperationException("Task credential was not isolated");
        });
    }
}
catch (Exception error)
{
    cases.Add(new { name = "atomic-per-task-credential-save-read-clear", status = "FAIL", error = error.ToString() });
    await File.WriteAllBytesAsync(args[0], JsonSerializer.SerializeToUtf8Bytes(cases));
    return 1;
}
await File.WriteAllBytesAsync(args[0], JsonSerializer.SerializeToUtf8Bytes(cases));
return 0;
