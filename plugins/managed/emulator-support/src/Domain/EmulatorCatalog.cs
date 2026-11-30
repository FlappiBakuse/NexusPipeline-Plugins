namespace NexusPipeline.Extensions.EmulatorSupport;

internal static class EmulatorVendors
{
    // Captured installation identities include this spelling; saved selections use lowercase.
    internal const string LdPlayer = "LdPlayer";
    internal const string BlueStacks = "BlueStacks";
    internal static readonly string[] All = [LdPlayer, BlueStacks];
    internal static int EvidenceCode(string vendor) => vendor switch
    {
        LdPlayer => 0, BlueStacks => 2,
        _ => throw new EmulatorFailure("emulator_installation_identity_invalid")
    };
}

internal static class EmulatorLayouts
{
    internal static readonly IReadOnlyList<EmulatorLayout> All = [
        new(EmulatorVendors.LdPlayer, "雷电模拟器 14", ["ldplayer", "leidian"],
            ["ldconsole.exe"],
            ["adb.exe"], [], [], ["dnplayer.exe", "LdVBoxHeadless.exe"]) { EnumerationArguments = ["list2"] },
        new(EmulatorVendors.BlueStacks, "BlueStacks Desktop 16", ["BlueStacks_polar"], ["HD-Player.exe"],
            ["HD-Adb.exe"], [], [], ["HD-Player.exe"])
    ];
}
