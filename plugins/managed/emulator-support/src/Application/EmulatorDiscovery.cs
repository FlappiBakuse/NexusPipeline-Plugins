namespace NexusPipeline.Extensions.EmulatorSupport;

internal sealed class EmulatorDiscovery(IEmulatorInventory host)
{
    internal async ValueTask<EmulatorDiscoveryResult> DiscoverAsync(bool supportsAndroid, CancellationToken cancellationToken)
    {
        if (!supportsAndroid) return new("notApplicable", [], []);
        var sources = new List<EmulatorSource>(); var diagnostics = new List<EmulatorDiagnostic>(); var ids = new HashSet<string>(StringComparer.Ordinal); long rawBytes = 0;
        foreach (var layout in EmulatorLayouts.All)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<EmulatorInstallation> installations;
            try { installations = await host.DiscoverAsync(layout, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception error) when (error is not OutOfMemoryException)
            { diagnostics.Add(new(layout.Vendor, null, "emulator_inventory_unavailable")); continue; }
            if (installations.Count > 128) throw new EmulatorFailure("emulator_installation_limit");
            if (installations.Count == 0) diagnostics.Add(new(layout.Vendor, null, "emulator_vendor_not_installed"));
            foreach (var installation in installations)
            {
                if (installation.Vendor != layout.Vendor || !ids.Add(installation.Id) || ids.Count > 128) throw new EmulatorFailure("emulator_installations_ambiguous");
                rawBytes += installation.Configurations.Sum(config => (long)config.Bytes.Length);
                if (rawBytes > 33554432) throw new EmulatorFailure("emulator_inventory_size_limit");
                try
                {
                    installation.Validate(); var enumeration = await EnumerateAsync(installation, cancellationToken);
                    enumeration = enumeration with { Instances = enumeration.Instances.Select(instance => instance with
                        { TargetId = EmulatorSelection.Identity(installation, instance) }).ToArray() };
                    sources.Add(new(installation, enumeration));
                    if (enumeration.State == "empty") diagnostics.Add(new(layout.Vendor, installation.Id, "emulator_instance_list_empty"));
                    if (installation.Adb is null) diagnostics.Add(new(layout.Vendor, installation.Id, "emulator_bundled_adb_missing"));
                    if (enumeration.Instances.Any(instance => instance.CandidatePorts.Count == 0)) diagnostics.Add(new(layout.Vendor, installation.Id, "emulator_adb_mapping_missing"));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (EmulatorException failure) { diagnostics.Add(new(layout.Vendor, installation.Id, failure.Code)); }
                catch (Exception error) when (error is not OutOfMemoryException) { diagnostics.Add(new(layout.Vendor, installation.Id, "emulator_enumeration_failed")); }
            }
        }
        return new(sources.Any(source => source.Enumeration.Instances.Count > 0) ? "discovered" : "unavailable", sources, diagnostics);
    }
    private async ValueTask<EmulatorEnumeration> EnumerateAsync(EmulatorInstallation installation, CancellationToken cancellationToken)
    {
        if (installation.Vendor == EmulatorVendors.BlueStacks)
        {
            if (installation.Configurations.Count == 0) throw new EmulatorFailure("bluestacks_config_missing");
            return EmulatorText.Result(installation.Configurations.SelectMany(config => BlueStacksPolicy.Parse(config).Instances).ToList(),
                "bluestacks_instance_ambiguous");
        }
        var mumu = installation.Vendor == EmulatorVendors.Mumu;
        var command = mumu ? new EmulatorCommand(installation.Control.Id, ["info", "-v", "all"]) : LdPlayerPolicy.List(installation);
        var result = await host.EnumerateAsync(installation, command, cancellationToken);
        if (result.State == "timeout") throw new EmulatorFailure("emulator_enumeration_timeout");
        if (result.State != "completed" || result.ExitCode != 0) throw new EmulatorFailure("emulator_enumeration_exit");
        return mumu ? MuMuPolicy.Parse(installation, result.StandardOutput) : LdPlayerPolicy.Parse(result.StandardOutput);
    }
}

internal sealed class EmulatorProvider : IEmulatorProvider
{
    public IReadOnlyList<EmulatorLayout> Layouts => EmulatorLayouts.All;
    public EmulatorTargetDescription Describe(EmulatorTarget target) => EmulatorTargetPolicy.Describe(target);
    public ValueTask<EmulatorDiscoveryResult> DiscoverAsync(IEmulatorInventory inventory, bool supportsAndroid,
        CancellationToken cancellationToken) => new EmulatorDiscovery(inventory).DiscoverAsync(supportsAndroid, cancellationToken);

    public EmulatorTarget Select(IReadOnlyList<EmulatorSource> sources, string targetId, string? endpoint, bool supportsAndroid) =>
        EmulatorSelection.Select(sources.Select(item => (item.Installation, item.Enumeration)).ToArray(), targetId, endpoint, supportsAndroid);

    public IEmulatorSession Open(IEmulatorHost host, EmulatorTarget target)
    {
        ArgumentNullException.ThrowIfNull(host); ArgumentNullException.ThrowIfNull(target);
        EmulatorSelection.Verify(target, target.Installation, target.Instance);
        return new EmulatorSession(host, target);
    }
}
