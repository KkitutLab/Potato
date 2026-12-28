using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ADOFAI;
using HarmonyLib;

namespace Potato;

internal sealed partial class EditorSession
{
    private Task writing;
    private string pendingFile;
    private bool recoverySave;
    private Task backup;
    private (long state, string path) lastBackup;
    private (long length, DateTime time) source;
    private static readonly AccessTools.FieldRef<scnEditor, bool> stall =
        AccessTools.FieldRefAccess<scnEditor, bool>("stallFileDialog");
    private static readonly Action<scnEditor> closeNotice = EditorMethod("CloseNotificationPopup");

    private static bool BeforeExport(scnEditor __instance, MethodBase __originalMethod, object[] __args)
    {
        if (!VirtualEditor.Owns(__instance)) return true;
        var session = Current;
        if (session.Stage is not (EditorStage.Editing or EditorStage.Rebuilding)) return false;
        try
        {
            // Stock reads a full JSON tree for every exported chart, including missing-file checks.
            if (session.source.length > 32 << 20 || session.Document.Count > 500000)
                throw new NotSupportedException("Chart exceeds the stock exporter memory budget. Use Save As.");
            bool ready = false, immediate = true;
            session.Flush(() =>
            {
                if (dirty(__instance) || string.IsNullOrEmpty(session.game.levelPath)) session.Save(SaveKind.Save, null, Retry);
                else if (immediate) ready = true;
                else Retry(true);
            }, waitForRebuild: true);
            immediate = false;
            if (!ready) return false;
            if (Stamp(session.game.levelPath) != session.source)
                throw new IOException("Chart changed outside the editor. Use Save As before exporting.");
            return true;
        }
        catch (Exception ex) { Report(__instance, ex); return false; }

        void Retry(bool ok)
        {
            if (ok && Current == session) __originalMethod.Invoke(__instance, __args);
        }
    }

    // Both stock export methods rewrite the source before copying it. The virtual
    // document is already saved atomically; never overwrite it with the sparse facade.
    private static IEnumerable<CodeInstruction> ExportCalls(IEnumerable<CodeInstruction> instructions)
    {
        var encode = AccessTools.DeclaredMethod(typeof(LevelData), "Encode");
        var write = AccessTools.DeclaredMethod(typeof(RDFile), "WriteAllText", new[] { typeof(string), typeof(string), typeof(Encoding) });
        int reads = 0, writes = 0;
        foreach (var code in instructions)
        {
            if (code.Calls(encode))
            {
                reads++;
                code.opcode = OpCodes.Call;
                code.operand = AccessTools.DeclaredMethod(typeof(EditorSession), nameof(ExportData));
            }
            else if (code.Calls(write))
            {
                writes++;
                code.operand = AccessTools.DeclaredMethod(typeof(EditorSession), nameof(ExportWrite));
            }
            yield return code;
        }
        if (reads != 1 || writes != 1) throw new InvalidOperationException("Unexpected level export contract");
    }

    private static string ExportData(LevelData level)
    {
        if (!OwnsFacade(level)) return level.Encode();
        if (Current == null || Current.Stage != EditorStage.Editing || dirty(Current.Editor) ||
            Stamp(Current.game.levelPath) != Current.source)
            throw new IOException("Chart changed during export");
        return null;
    }

    private static void ExportWrite(string path, string data, Encoding encoding)
    {
        if (data != null) RDFile.WriteAllText(path, data, encoding);
    }

    private static IEnumerator ReplacePrompt(scnEditor editor, string path, Action<bool> complete)
    {
        var expected = Stamp(path);
        if (expected.Item1 < 0) { complete(true); yield break; }
        bool? choice = null;
        editor.ShowNotificationPopup("Replace " + path + "?", new[]
        {
            new scnEditor.NotificationAction("Replace", () => choice = true),
            new scnEditor.NotificationAction("Cancel", () => choice = false)
        });
        while (!choice.HasValue) yield return null;
        closeNotice(editor);
        complete(choice.Value && expected == Stamp(path));
    }

    private static (long, DateTime) Stamp(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists) return (-1, default);
        if (Linked(file)) throw new IOException("Refusing a linked chart path");
        return (file.Length, file.LastWriteTimeUtc);
    }

    [StructLayout(LayoutKind.Explicit, Size = 592)]
    private struct FindData { [FieldOffset(36)] internal uint Tag; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstFileW(string path, out FindData data);

    [DllImport("kernel32.dll")]
    private static extern bool FindClose(IntPtr handle);

    // OneDrive and similar folders mark ordinary files as reparse points. Only a name surrogate leads to another file.
    private static bool Linked(FileInfo file)
    {
        if ((file.Attributes & FileAttributes.ReparsePoint) == 0) return false;
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return true;
        var handle = FindFirstFileW(file.FullName, out var data);
        if (handle == new IntPtr(-1)) return true;
        FindClose(handle);
        return NameSurrogate(data.Tag);
    }

    // On Linux, names that differ only in case are two files.
    private static readonly bool CaseMatters = RuntimeInformation.IsOSPlatform(OSPlatform.Linux);

    internal static bool SameFile(string a, string b, bool caseMatters) =>
        string.Equals(a, b, caseMatters ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    internal static bool NameSurrogate(uint tag) => (tag & 0x20000000) != 0;

    // Each save keeps the chart it replaced. Leave every file that does not carry our own generated name.
    internal static void PruneBackups(string chart, int keep)
    {
        string prefix = Path.GetFileName(chart) + ".";
        var old = new DirectoryInfo(Path.GetDirectoryName(chart)).GetFiles("*.bak").Where(f =>
            f.Name.Length == prefix.Length + 36 && f.Name.StartsWith(prefix, StringComparison.Ordinal) &&
            Guid.TryParseExact(f.Name.Substring(prefix.Length, 32), "N", out _)).OrderByDescending(f => f.LastWriteTimeUtc).Skip(keep);
        foreach (var file in old)
            try { file.Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Main.Warn("Old backup kept: " + ex.Message); }
    }

    private void FinishWrite()
    {
        if (writing != null && !writing.IsCompleted)
            try { writing.GetAwaiter().GetResult(); } catch (Exception ex) { Main.Warn(ex.Message); }
        writing = null;
        if (pendingFile == null) return;
        try { File.Delete(pendingFile); } catch (Exception ex) { Main.Warn(ex.Message); }
        pendingFile = null;
    }

    internal bool BackingUp => backup is { IsCompleted: false };

    private void FinishBackup()
    {
        if (backup == null) return;
        try { backup.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Main.Warn("Backup failed: " + ex.Message); }
        backup = null;
    }

    // The timer starts this on any frame, so the chart has to stay editable. Like stock, a failure only leaves the old backup.
    private void StartBackup()
    {
        if (BackingUp) return;
        FinishBackup();
        string original = Path.GetFullPath(game.levelPath), folder = Path.GetDirectoryName(original);
        string path = Path.Combine(folder, string.Equals(Path.GetFileNameWithoutExtension(original), "backup", StringComparison.OrdinalIgnoreCase)
            ? "backup2.adofai" : "backup.adofai");
        long state = Document.StateId;
        if (lastBackup == (state, path) && File.Exists(path)) return;
        int count = Document.Count;
        var write = Document.Snapshot();
        var token = lifetime.Token;
        backup = Task.Run(() =>
        {
            string temp = Temporary(path);
            try
            {
                bool exists = Stamp(path).Item1 >= 0;
                write(temp, token);
                Verify(temp, count, token);
                token.ThrowIfCancellationRequested();
                if (exists) File.Replace(temp, path, null);
                else File.Move(temp, path);
                lastBackup = (state, path);
            }
            finally { File.Delete(temp); }
        }, token);
    }

    private static string Temporary(string path) =>
        Path.Combine(Path.GetDirectoryName(path), ".potato-" + Guid.NewGuid().ToString("N") + ".tmp");

    private static void Verify(string temp, int count, CancellationToken token)
    {
        using (var stream = File.Open(temp, FileMode.Open, FileAccess.Write, FileShare.None)) stream.Flush(true);
        using var draft = StreamingChartLoader.Scan(temp, token);
        if (draft.Status != LoadResult.Successful || draft.LogicalFloorCount != count)
            throw new InvalidDataException(draft.Reason ?? "Saved chart failed verification");
    }

    private static string Destination(string path, string name)
    {
        bool dialog = string.IsNullOrEmpty(path);
        if (dialog) path = (string)AccessTools.DeclaredMethod(AccessTools.TypeByName("UnityFileDialog.FileBrowser"), "SaveFile")
            .Invoke(null, new object[] { Persistence.GetLastUsedFolder(), name, RDString.Get("editor.dialog.adofaiLevelDescription"),
                GCS.levelTextExtensions, RDString.Get("editor.dialog.saveLevel") });
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = VirtualTileModule.LocalPath(path, dialog);
        if (!path.EndsWith(".adofai", StringComparison.OrdinalIgnoreCase)) path += ".adofai";
        return Path.GetFullPath(path);
    }

    private void Persist(string path)
    {
        filename(Editor);
        Persistence.UpdateLastUsedFolder(path);
        Persistence.UpdateLastOpenedLevel(path);
        DiscordController.instance?.UpdatePresence();
    }

    public void Save(SaveKind kind, string path, Action<bool> done)
    {
        void Start()
        {
            bool called = false;
            void Finish(bool ok)
            {
                if (called) return;
                called = true;
                done?.Invoke(ok);
            }
            Editor.StartCoroutine(Run(SaveCo(kind, path, Finish), ex =>
            {
                Report(Editor, ex);
                Finish(false);
            }));
        }
        if (Stage == EditorStage.Recovery && kind == SaveKind.SaveAs) Start();
        else Flush(Start, () => done?.Invoke(false), waitForRebuild: kind is SaveKind.Save or SaveKind.SaveAs);
    }

    private IEnumerator SaveCo(SaveKind kind, string path, Action<bool> done)
    {
        var previous = Stage;
        recoverySave = previous == EditorStage.Recovery;
        bool saved = false;
        Stage = EditorStage.Saving;
        try
        {
            while (stall(Editor)) yield return null;
            // Save As can choose the file that a backup is about to replace.
            while (BackingUp) yield return null;
            string original = game.levelPath;
            if (kind == SaveKind.Save && string.IsNullOrEmpty(original)) kind = SaveKind.SaveAs;
            if (kind == SaveKind.Save && !string.IsNullOrEmpty(original)) path = original;
            else path = Destination(path, kind == SaveKind.New || string.IsNullOrEmpty(original)
                ? "level" : Path.GetFileNameWithoutExtension(original));
            if (path != null)
            {
                if (recoverySave && !string.IsNullOrEmpty(original) &&
                    SameFile(Path.GetFullPath(original), path, CaseMatters))
                    throw new IOException("Choose a different filename for recovery.");
                if (kind is SaveKind.New or SaveKind.SaveAs)
                {
                    bool replace = false;
                    yield return ReplacePrompt(Editor, path, result => replace = result);
                    if (!replace) { Stage = previous; done(false); yield break; }
                }
                if (kind == SaveKind.New)
                {
                    Stage = previous;
                    yield return Open(Editor, path, true);
                }
                else yield return Write(kind, Path.GetFullPath(path));
                saved = true;
            }
        }
        finally
        {
            recoverySave = false;
            if (Stage == EditorStage.Saving) Stage = previous;
        }
        done(saved);
    }

    private IEnumerator Write(SaveKind kind, string path)
    {
        if (!path.EndsWith(".adofai", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose an .adofai file");
        var expected = Stamp(path);
        if (kind != SaveKind.New && !string.IsNullOrEmpty(game.levelPath) &&
            SameFile(path, Path.GetFullPath(game.levelPath), CaseMatters) && expected != source)
            throw new IOException("Chart changed outside the editor. Use Save As with a different filename.");
        string temp = pendingFile = Temporary(path);
        long revision = Document.Revision, state = Document.StateId;
        int count = Document.Count;
        var token = lifetime.Token;
        try
        {
            var task = writing = Task.Run(() =>
            {
                Document.WriteTemp(temp, revision, token);
                Verify(temp, count, token);
            }, token);
            while (!task.IsCompleted) yield return null;
            task.GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
            if (Document.Revision != revision || Stamp(path) != expected ||
                kind != SaveKind.New && (Current != this || !Owns(Editor) || Stage != EditorStage.Saving))
                throw new IOException("Chart changed during save");
            if (expected.Item1 < 0) File.Move(temp, path);
            else File.Replace(temp, path, path + "." + Guid.NewGuid().ToString("N") + ".bak");
            pendingFile = null;
            PruneBackups(path, 3);
        }
        finally { FinishWrite(); }
        Document.MarkSaved(state);
        if (kind == SaveKind.New) yield break;
        game.levelPath = path;
        try
        {
            source = Stamp(path);
            UpdateDirty();
            Persist(path);
            if (kind == SaveKind.SaveAs && !recoverySave) game.ReloadAssets(true, false);
            Editor.ShowNotification(RDString.Get("editor.notification.levelSaved"));
        }
        catch (Exception ex) { Main.Warn("File saved, editor refresh failed: " + ex.Message); }
    }
}
