namespace NexusPipeline.Extensions.EmulatorSupport;

internal static class EmulatorTargetPolicy
{
    internal static EmulatorTargetDescription Describe(EmulatorTarget target)
    {
        var installation = target.Installation;
        var instance = target.Instance;
        if (installation.Vendor == EmulatorVendors.LdPlayer && instance.Index is >= 0)
            return new([new(null, "vms/leidian" + instance.Index.Value)], LdPlayerPolicy.Control(target, true), LdPlayerPolicy.Control(target, false));
        if (installation.Vendor == EmulatorVendors.BlueStacks && EmulatorPaths.Selector(instance.Identity))
        {
            var locations = installation.Configurations.Where(config => instance.ConfigIds.Contains(config.Id))
                .Select(config => new EmulatorInstanceLocation(config.Id, instance.Identity)).ToArray();
            return new(locations, null, null);
        }
        throw new EmulatorException("emulator_target_source_unbound");
    }
}
