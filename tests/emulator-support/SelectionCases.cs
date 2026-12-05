using NexusPipeline.Extensions.EmulatorSupport;
using static Fixtures;

internal static class SelectionCases
{
    internal static void Run(Action<string, Action> run)
    {
        foreach (var vendor in EmulatorVendors.All)
        {
            run("target-has-physical-install-tool-and-explicit-instance/" + vendor, () => {
                var target = Target(vendor); Assert(target.Id.Length == 64 && target.Fingerprint.Length == 64 && target.Instance.DisplayName == "same display");
                var other = target.Installation with { Id = "other", RootPhysicalId = "other-physical-root" };
                Assert(EmulatorSelection.Identity(other, target.Instance) != target.Id);
                Reject(() => EmulatorSelection.Select([(target.Installation, new("enumerated", [target.Instance]))], target.Id, target.Endpoint, false), "emulator_script_android_unsupported");
            });
            run("target-cannot-follow-updated-reinstalled-or-replaced-tool/" + vendor, () => {
                var target = Target(vendor);
                foreach (var changed in new[] { target.Installation with { Control = target.Installation.Control with { Sha256 = new string('b', 64) } },
                    target.Installation with { RootPhysicalId = "replacement-root" }, target.Installation with { Adb = target.Installation.Adb! with { Revision = 2 } } })
                    Reject(() => EmulatorSelection.Verify(target, changed, target.Instance), "emulator_target_changed");
                Reject(() => EmulatorSelection.Verify(target, target.Installation, target.Instance with { CandidatePorts = [5557] }), "emulator_target_changed");
            });
        }
        foreach (var invalid in new[] { "10.0.0.1:5555", "127.0.0.1:0", "127.0.0.1:65536", "127.0.0.1:+5555", "localhost:5555/path", "evil.localhost:5555" })
            run("endpoint-reject/" + invalid, () => Reject(() => EmulatorPaths.Endpoint(invalid), "emulator_endpoint_invalid"));
        run("endpoint-canonicalizes-local-alias-without-dns-and-keeps-ipv6", () => {
            Assert(EmulatorPaths.Endpoint("localhost:5555") == "127.0.0.1:5555" && EmulatorPaths.Endpoint("[::1]:5555") == "[::1]:5555");
        });
        run("same-display-multiple-installations-require-explicit-source-and-unique-port", () => {
            var target = Target(EmulatorVendors.LdPlayer); var other = Install(EmulatorVendors.LdPlayer, "second-install");
            var second = target.Instance with { CandidatePorts = [5557] }; var sources = new[] { (target.Installation, new EmulatorEnumeration("enumerated", [target.Instance])), (other, new EmulatorEnumeration("enumerated", [second])) };
            var selected = EmulatorSelection.Select(sources, EmulatorSelection.Identity(other, second), "127.0.0.1:5557", true);
            Assert(selected.Installation.Id == other.Id);
            Reject(() => EmulatorSelection.Select(sources, target.Instance.DisplayName, target.Endpoint, true), "emulator_instance_deleted");
            Reject(() => EmulatorSelection.Select([(target.Installation, new("enumerated", [target.Instance])), (other, new("enumerated", [target.Instance]))], target.Id, target.Endpoint, true), "emulator_endpoint_ambiguous");
        });
        run("frozen-source-detects-original-byte-sha-changes-and-keeps-utf16", () => {
            var bytes = System.Text.Encoding.Unicode.GetPreamble().Concat(System.Text.Encoding.Unicode.GetBytes("bst.instance.Pie64.adb_port=5555")).ToArray();
            var config = new EmulatorConfig("cfg", "bluestacks.conf", "physical", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)), 1, bytes);
            config.Validate(); Assert(EmulatorText.Decode(config.Bytes.Span) == "bst.instance.Pie64.adb_port=5555"); bytes[^1] = 1; Reject(config.Validate, "emulator_config_identity_invalid");
        });
        run("tool-paths-refuse-traversal-ads-outside-root-and-command-files", () => {
            var installation = Install(EmulatorVendors.LdPlayer); installation.Validate();
            foreach (var path in new[] { "C:\\Other\\ldconsole.exe", "C:\\Tools\\installation\\..\\ldconsole.exe", "C:\\Tools\\installation\\ldconsole.exe:stream", "C:\\Tools\\installation\\ldconsole.cmd" })
                Reject(() => (installation with { Control = installation.Control with { Path = path } }).Validate());
        });
        run("configuration-snapshot-rejects-path-and-physical-aliases", () => {
            var first = Config("bst.instance.Pie64.adb_port=5555", "data/bluestacks.conf", "one");
            foreach (var second in new[] { first with { Id = "two", PhysicalId = "other", RelativePath = "DATA/BLUESTACKS.CONF" },
                first with { Id = "two", RelativePath = "copy/bluestacks.conf" } })
                Reject(() => Install(EmulatorVendors.BlueStacks, "blue", [first, second]).Validate(), "emulator_config_set_invalid");
        });
    }
}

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
