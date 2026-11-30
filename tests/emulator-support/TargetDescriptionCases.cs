using NexusPipeline.Extensions.EmulatorSupport;
using static Fixtures;

internal static class TargetDescriptionCases
{
    internal static void Run(Action<string, Action> run)
    {
        run("saved-vendor-target-identities-remain-stable", () => {
            Assert(Target(EmulatorVendors.LdPlayer).Id == "77f0fb19d4a7a72bd2cc77fff8e9eb5abd0aa5fe5db3ae05f159903d0692a173");
            Assert(Target(EmulatorVendors.BlueStacks).Id == "c836950866bd128e99867efee8f0eb3a2e845dc1d3c3eb15fe9844a38593c844");
        });
        run("vendor-description-declares-frozen-command-and-instance-location", () => {
            var provider = new EmulatorProvider();
            var ld = provider.Describe(Target(EmulatorVendors.LdPlayer));
            Assert(ld.Launch!.Arguments.SequenceEqual(new[] { "launch", "--index", "0" }) &&
                ld.Quit!.Arguments.SequenceEqual(new[] { "quit", "--index", "0" }) && ld.Locations.Single().RelativePath == "vms/leidian0");
            var blue = provider.Describe(Target(EmulatorVendors.BlueStacks));
            Assert(blue.Launch is null && blue.Quit is null);
            Assert(provider.Layouts.Select(value => value.Vendor).SequenceEqual(new[] { EmulatorVendors.LdPlayer, EmulatorVendors.BlueStacks }));
        });
        run("vendor-instance-directory-is-derived-only-from-selected-configurations", () => {
            var target = Target(EmulatorVendors.BlueStacks);
            var chosen = Config("bst.instance.Pie64.adb_port=5555", "data/Pie64.conf", "selected");
            var other = Config("bst.instance.Pie64_2.adb_port=5557", "other/Pie64_2.conf", "other");
            target = target with { Installation = target.Installation with { Configurations = [chosen, other] },
                Instance = target.Instance with { ConfigIds = [chosen.Id] } };
            var location = EmulatorTargetPolicy.Describe(target).Locations.Single();
            Assert(location.ConfigurationId == "selected" && location.RelativePath == "Pie64");
        });
    }
}
