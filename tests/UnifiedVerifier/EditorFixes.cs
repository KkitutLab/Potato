using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ADOFAI;
using HarmonyLib;
using Potato;
using E = ADOFAI.LevelEventType;

internal sealed partial class VirtualFixture
{
    static void EditorFixes(string dir)
    {
        dir = Directory.CreateDirectory(Path.Combine(dir, "fixes")).FullName;
        BackupBesideEdits(dir);
    }

    static string ChartText(string settings, IEnumerable<string> actions, IEnumerable<string> decorations, int floors = 4) =>
        "{\"settings\":{" + settings + "},\"angleData\":[" + string.Join(",", Enumerable.Repeat("0", floors)) + "],\"actions\":[" +
        string.Join(",", actions) + "],\"decorations\":[" + string.Join(",", decorations) + "]}";

    static void BackupBesideEdits(string dir)
    {
        string path = Path.Combine(dir, "backup-source.adofai"), before = path + ".1", late = path + ".2", after = path + ".3";
        File.WriteAllText(path, ChartText("\"version\":19,\"bpm\":120", new[] { "{\"floor\":2,\"eventType\":\"Twirl\"}" }, new[] { Row("a", 1) }));
        using var d = Open(path);
        Project(d);
        d.WriteTemp(before, d.Revision, default);
        var write = d.Snapshot();
        var edit = d.Begin(d.Revision, LogicalSelection.Range(1, 1), true);
        edit.SetAngle(2, 45);
        edit.Splice(3, 1, new[] { 90f, 180f });
        edit.Remove(d.RowAt(1, E.AddDecoration, true, 0).Key);
        Commit(d, edit);
        write(late, default);
        d.WriteTemp(after, d.Revision, default);
        Check(File.ReadAllBytes(late).SequenceEqual(File.ReadAllBytes(before)), "a backup holds the state it started with");
        Check(!File.ReadAllBytes(after).SequenceEqual(File.ReadAllBytes(before)), "a save holds the edit");
        Console.WriteLine("Backup beside edits PASS");
    }
}
