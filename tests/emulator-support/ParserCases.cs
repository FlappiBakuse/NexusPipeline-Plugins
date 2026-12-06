using NexusPipeline.Extensions.EmulatorSupport;
using static Fixtures;

internal static class ParserCases
{
    internal static void Run(Action<string, Action> run)
    {
        run("ldplayer-fourteen-native-list2-preserves-pid-title-and-adb-candidates", () => {
            var rows = LdPlayerPolicy.Parse("0,雷电模拟器,0,0,0,-1,-1,1280,720,240\n2,name,with,comma,1704224,1705746,1,27704,24056,1280,720,240").Instances;
            Assert(rows.Count == 2 && rows[0].DisplayName == "雷电模拟器" && rows[0].ProcessId is null &&
                   rows[1].DisplayName == "name,with,comma" && rows[1].ProcessId == 27704 &&
                   rows[1].CandidatePorts.SequenceEqual(new[] { 5559 }));
        });
        run("ldplayer-fourteen-keeps-numeric-title-components-and-validates-the-tail", () => {
            var row = LdPlayerPolicy.Parse("0,Title,12,34,1,0,0,1,5500,5600,1280,720,240").Instances.Single();
            Assert(row.DisplayName == "Title,12,34,1" && row.ProcessId == 5500);
        });
        run("ldplayer-fourteen-starting-rows-do-not-hide-other-instances", () => {
            var rows = LdPlayerPolicy.Parse("0,雷电模拟器,0,0,0,-1,-1,1280,720,240\n1,验收，对照,329186,328968,2,17692,-1,1280,720,240\n2,验收第二台,459578,394732,2,15796,-1,1280,720,240").Instances;
            Assert(rows.Count == 3 && rows[1].DisplayName == "验收，对照" && rows[1].ProcessId is null && rows[2].ProcessId is null &&
                   rows[1].CandidatePorts.SequenceEqual(new[] { 5557 }) &&
                   rows[2].CandidatePorts.SequenceEqual(new[] { 5559 }));
        });
        run("ldplayer-seven-column-rows-retain-window-state-and-pid", () => {
            var rows = LdPlayerPolicy.Parse("0,LDPlayer,2032678,1704928,1,7456,3500\n1,LDPlayer-1,0,0,0,-1,0").Instances;
            Assert(rows.Count == 2 && rows[0].Index == 0 && rows[0].ProcessId == 7456 && rows[1].ProcessId is null &&
                   rows[1].CandidatePorts.SequenceEqual(new[] { 5557 }));
        });
        run("ldplayer-seven-column-rows-keep-numeric-title-components", () => {
            var row = LdPlayerPolicy.Parse("0,Title,12,34,1,5000,6000,1,5500,5600").Instances.Single();
            Assert(row.DisplayName == "Title,12,34,1" && row.ProcessId == 5500);
        });
        foreach (var invalid in new[] { "3,one", "error: list unavailable", "-1,bad,0,0,0,-1,-1,1280,720,240",
            "29991,overflow,0,0,0,-1,-1,1280,720,240", "0,name,0,0,3,123,456,1280,720,240", "0,name,0,0,2,123,456",
            "0,name,0,0,0,-1,-1,1280,720,240\n00,alias,0,0,0,-1,-1,1280,720,240",
            "0,name,0,0,1,not-pid,0,1280,720,240", "0,name,0,0,0,-1,-1,1280,720,0" })
            run("ldplayer-reject/" + invalid, () => Reject(() => LdPlayerPolicy.Parse(invalid)));
        run("bluestacks-status-port-precedes-static-port-without-changing-instance-id", () => {
            var row = BlueStacksPolicy.Parse(Config("bst.instance.Baklava64_u1.adb_port=\"6610\"\nbst.instance.Baklava64_u1.status.adb_port=\"6611\"\nbst.instance.Other.adb_port=\"5559\"", "Baklava64_u1.conf")).Instances.Single();
            Assert(row.Identity == "Baklava64_u1" && row.DisplayName == row.Identity && row.CandidatePorts.Single() == 6611);
        });
        foreach (var content in new[] { "{\"instance.Pie64.adb_port\":5555}", "{\"Pie64\":{\"adbPort\":5555}}", "{\"bst\":{\"instance\":{\"Pie64\":{\"adb_port\":5555}}}}" })
            run("bluestacks-rejects-legacy-json/" + content.Length, () => Reject(() => BlueStacksPolicy.Parse(Config(content))));
        run("bluestacks-ignores-legacy-keys-and-other-guests", () => {
            Assert(BlueStacksPolicy.Parse(Config("instance.Pie64.adb_port=5555\nbst.instance.Pie64.adbPort=5555\nbst.instance.Other.adb_port=5559")).Instances.Single().CandidatePorts.Count == 0);
        });
        run("bluestacks-retains-a-configured-port-while-stopped", () => {
            Assert(BlueStacksPolicy.Parse(Config("bst.instance.Pie64.adb_port=6610")).Instances.Single().CandidatePorts.Single() == 6610);
            Assert(BlueStacksPolicy.Parse(Config("bst.instance.Pie64.adb_port=6610\nbst.instance.Pie64.status.adb_port=0")).Instances.Single().CandidatePorts.Single() == 6610);
        });
        foreach (var invalid in new[] { "bst.instance.Pie64.status.adb_port=\"65536\"",
            "bst.instance.Pie64.status.adb_port=6610\nbst.instance.Pie64.status.adb_port=6611", "garbage output" })
            run("bluestacks-reject/" + invalid.Length, () => Reject(() => BlueStacksPolicy.Parse(Config(invalid))));
        run("vendor-empty-output-has-explicit-empty-state", () => {
            Assert(LdPlayerPolicy.Parse("").State == "empty" && BlueStacksPolicy.Parse(Config("# comment only")).Instances.Single().CandidatePorts.Count == 0);
        });
    }
}
