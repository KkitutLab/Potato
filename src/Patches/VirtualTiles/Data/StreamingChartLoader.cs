using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using ADOFAI;

namespace Potato;

internal static partial class StreamingChartLoader
{
    internal static ChartDraft Scan(string path, CancellationToken cancel) => Scan(path, cancel, false);

    internal static ChartDraft Scan(string path, CancellationToken cancel, bool editor)
    {
        var draft = new ChartDraft();
        if (editor) draft.Extensions = new();
        try
        {
            cancel.ThrowIfCancellationRequested();
            using var file = Open(path);
            var modified = File.GetLastWriteTimeUtc(path);
            long length = file.Length;
            var cache = ChartBinaryCache.Open(file, modified, editor, cancel);
            ChartDraft cached = null;
            bool hit = cache != null && cache.TryRead(out cached);
            if (hit) draft = cached;
            else new Reader(file, cancel, draft).Root(false);
            if (!hit && editor)
                draft.Actions.Sort((a, b) => a.Floor != b.Floor ? a.Floor.CompareTo(b.Floor) : a.Ordinal.CompareTo(b.Ordinal));
            if (modified != File.GetLastWriteTimeUtc(path) || file.Length != length)
                throw new IOException("Chart changed during scan");
            if (draft.Version > 19)
            {
                draft.Status = LoadResult.FutureVersion;
                draft.Reason = "Future chart version";
            }
            else draft.Status = LoadResult.Successful;
            if (!hit && draft.Status == LoadResult.Successful) cache?.Save(draft);
        }
        catch (Exception e) when (e is FormatException or OverflowException or InvalidCastException
            or ArgumentException or IOException or UnauthorizedAccessException)
        {
            draft.Dispose();
            draft.Reason = e.Message;
            draft.Status = e switch
            {
                UnauthorizedAccessException => LoadResult.UnauthorizedAccess,
                FileNotFoundException or DirectoryNotFoundException => LoadResult.MissingFile,
                _ => LoadResult.Error
            };
            draft.UseStock = draft.Status == LoadResult.Error;
        }
        catch { draft.Dispose(); throw; }
        return draft;
    }

    internal static Dictionary<string, object> ScanSettingsOnly(string path)
    {
        using var file = Open(path);
        using var draft = new ChartDraft();
        new Reader(file, CancellationToken.None, draft).Root(true);
        return draft.Settings;
    }

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);

    private sealed partial class Reader
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly FileStream file;
        private readonly CancellationToken cancel;
        private readonly ChartDraft draft;
        private readonly byte[] buffer;
        private readonly byte[] number = new byte[128];
        private readonly byte[][] decimalKeys = new byte[256][];
        private readonly float[] decimalValues = new float[256];
        private byte[] scratch = new byte[4096];
        private int pos, end, start = -1, used;
        private bool unsorted;
        private long actionsOffset = -1;
        private int[] ordinals;
        private long extensionBytes;

        internal Reader(FileStream file, CancellationToken cancel, ChartDraft draft, byte[] window = null)
        {
            this.file = file;
            this.cancel = cancel;
            this.draft = draft;
            buffer = window ?? new byte[1 << 20];
        }

        private FormatException Error(string message = "Invalid chart JSON") =>
            new($"{message} at byte {file?.Position - end + pos ?? pos}");

        private void Capture()
        {
            int n = pos - start;
            if (used + n > 32 << 20) throw Error("Oversized chart record");
            while (used + n > scratch.Length) Array.Resize(ref scratch, scratch.Length * 2);
            Buffer.BlockCopy(buffer, start, scratch, used, n);
            used += n;
        }

        private int Refill()
        {
            if (file == null) return -1;
            cancel.ThrowIfCancellationRequested();
            if (start >= 0) { Capture(); start = 0; }
            pos = 0;
            end = file.Read(buffer, 0, buffer.Length);
            return end == 0 ? -1 : buffer[0];
        }

        private void LookAhead()
        {
            if (file.Position == file.Length) return;
            cancel.ThrowIfCancellationRequested();
            int remaining = end - pos;
            Buffer.BlockCopy(buffer, pos, buffer, 0, remaining);
            pos = 0;
            end = remaining + file.Read(buffer, remaining, buffer.Length - remaining);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int Peek() => pos < end ? buffer[pos] : Refill();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int Space()
        {
            int c;
            while (true)
            {
                c = Peek();
                if (c == 32 || c == 9 || c == 13 || c == 10) pos++;
                else if (c == 239) { pos++; Expect(187); Expect(191); }
                else return c;
            }
        }

        private void Expect(int c)
        {
            if (Peek() != c) throw Error();
            pos++;
        }

        // MiniJSON skips commas between tokens, including before the first value.
        private bool More(int close, bool first = false)
        {
            int c = Space();
            if (c == ',')
            {
                if (!first) { pos++; c = Space(); }
                if (c == ',')
                {
                    bool capturing = start >= 0;
                    if (capturing) { Capture(); start = -1; }
                    do { pos++; c = Space(); } while (c == ',');
                    if (capturing) start = pos;
                }
            }
            else if (!first && c != close && start >= 0)
            {
                // Retained records need a real boundary for editor field edits and saves.
                Capture();
                start = pos;
                if (used == scratch.Length) Array.Resize(ref scratch, used + 1);
                scratch[used++] = (byte)',';
            }
            if (c == close) { pos++; return false; }
            return true;
        }

        private byte[] Source()
        {
            if ((extensionBytes += used) > 64 << 20) throw Error("Extension budget exceeded");
            var source = new byte[used];
            Buffer.BlockCopy(scratch, 0, source, 0, used);
            return source;
        }

        internal void Root(bool metadata)
        {
            var keys = new HashSet<string>();
            string path = null;
            Space();
            Expect('{');
            if (!More('}', true)) throw Error();
            do
            {
                Space();
                string key = (string)Record(1, '"');
                if (!keys.Add(key)) throw Error("Duplicate section " + key);
                Space();
                Expect(':');
                Space();
                if (key == "settings")
                {
                    draft.Settings = (Dictionary<string, object>)Record(1, '{');
                    if (metadata) return;
                    draft.SettingsSource = Source();
                    draft.Version = draft.Settings.TryGetValue("version", out var v) ? Convert.ToInt32(v) : 1;
                }
                else if (metadata) Skip(1);
                else if (key == "angleData" || key == "pathData")
                {
                    if (draft.Angles != null) throw Error("Multiple paths");
                    if (key == "angleData") draft.Angles = Angles();
                    else
                    {
                        path = (string)Record(1, '"');
                        draft.Angles = FloorHelper.MigratePathData(path);
                    }
                    int count = draft.LogicalFloorCount = checked(draft.Angles.Length + 1);
                    draft.TwirlBits = new ulong[(count + 63L) >> 6];
                    draft.Presence = new ulong[draft.TwirlBits.Length];
                    if (draft.Extensions != null) ordinals = new int[count];
                }
                else if (key == "actions")
                {
                    actionsOffset = file.Position - end + pos;
                    if (draft.Angles == null) Skip(1);
                    else Rows(false, null);
                }
                else if (key == "decorations") Rows(true, null);
                else if (draft.Extensions != null)
                {
                    CaptureValue(1);
                    draft.Extensions.Add(key, Source());
                }
                else Skip(1);
            } while (More('}'));
            // MiniJSON does not look at what follows the root.
            if (draft.Settings == null || draft.Angles == null || actionsOffset < 0) throw Error();
            if (path != null && (draft.Version < 5 || draft.Settings.TryGetValue("legacySpriteTiles", out var legacy) && legacy is true))
            {
                draft.LegacyPath = path;
                // Relative directions in the sprite maker differ from MigratePathData.
                // Keep a mesh equivalent for the first structural edit.
                double entry = 4.71238899230957;
                for (int i = 0; i < path.Length; i++)
                {
                    if ((i & 65535) == 0) cancel.ThrowIfCancellationRequested();
                    double exit = FloorHelper.PathIdToRadians(path[i], entry, true);
                    if (!FloorHelper.TryGetPathInDegrees(path[i], out _))
                        draft.Angles[i] = (float)((450 - exit * (180 / Math.PI)) % 360);
                    entry = (exit + 3.1415927410125732) % 6.2831854820251465;
                }
            }
            if (!parsedActions) { Rewind(); Rows(false, null); }
            if (unsorted)
            {
                var mixed = new HashSet<int>();
                foreach (var row in draft.Actions)
                    if ((uint)row.Floor < draft.LogicalFloorCount && VirtualRegionRecord.Contains(draft.Presence, row.Floor))
                        mixed.Add(row.Floor);
                if (mixed.Count != 0) { draft.Mixed.Clear(); Rewind(); Rows(false, mixed); }
            }
        }

        private bool parsedActions;
        private void Rewind()
        {
            file.Position = actionsOffset;
            pos = end = 0;
        }

        private float[] Angles()
        {
            Expect('[');
            if (!More(']', true)) return Array.Empty<float>();
            if (LargeArray()) return ParallelAngles();
            const int size = 65536;
            var pages = new List<float[]>();
            float[] page = null;
            int n = 0;
            do
            {
                if ((n & 65535) == 0) pages.Add(page = new float[size]);
                page[n & 65535] = Number();
                n = checked(n + 1);
            } while (More(']'));
            var result = new float[n];
            for (int i = 0; i < pages.Count; i++)
                Array.Copy(pages[i], 0, result, i * size, Math.Min(size, n - i * size));
            return result;
        }

        // As MiniJSON: a word with a decimal point is a float, any other an int, and what does not parse is zero.
        private float Number(bool read = true)
        {
            int n = 0;
            bool negative = Peek() == '-';
            if (negative) { number[n++] = (byte)'-'; pos++; }
            int c = Peek();
            long value = 0;
            while ((uint)(c - '0') <= 9)
            {
                if (n == number.Length) throw Error();
                number[n++] = (byte)c;
                if (value < 1L << 40) value = value * 10 + c - '0';
                pos++;
                c = Peek();
            }
            if (n == 0) throw Error();
            if (WordEnd(c)) return value > (negative ? 2147483648L : int.MaxValue) ? 0 : negative ? -value : value;
            bool point = false;
            do
            {
                if (n == number.Length) throw Error();
                point |= c == '.';
                number[n++] = (byte)c;
                pos++;
                c = Peek();
            } while (!WordEnd(c));
            if (!read) return 0;
            int bucket = 0;
            for (int i = 0; i < n; i++) bucket = (bucket * 31 + number[i]) & 255;
            var cached = decimalKeys[bucket];
            if (cached != null && cached.Length == n)
            {
                int i = 0;
                while (i < n && cached[i] == number[i]) i++;
                if (i == n) return decimalValues[bucket];
            }
            Span<char> digits = stackalloc char[n];
            for (int i = 0; i < n; i++) digits[i] = (char)number[i];
            float result;
            if (point) float.TryParse(digits, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out result);
            else
            {
                int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out int whole);
                result = whole;
            }
            if (cached == null || cached.Length != n) cached = decimalKeys[bucket] = new byte[n];
            Buffer.BlockCopy(number, 0, cached, 0, n);
            decimalValues[bucket] = result;
            return result;
        }

        // The end of a worker's buffer is not the end of a word.
        private bool WordEnd(int c)
        {
            if (c < 0) throw Error();
            return c is ',' or ']' or '}' or ' ' or '\t' or '\r' or '\n' or '{' or '[' or ':' or '"';
        }

        private struct EventTypeEntry
        {
            internal byte[] Utf8;
            internal uint Hash;
            internal int TypeId;
            internal bool EditorValid;
        }

        private static readonly EventTypeEntry[] EventTypeTable = BuildEventTypeTable();

        private static EventTypeEntry[] BuildEventTypeTable()
        {
            string[] names = Enum.GetNames(typeof(LevelEventType));
            int cap = 1;
            while (cap < names.Length * 4) cap <<= 1;
            var table = new EventTypeEntry[cap];
            int mask = cap - 1;
            foreach (string name in names)
            {
                var e = (LevelEventType)Enum.Parse(typeof(LevelEventType), name);
                byte[] utf8 = Utf8.GetBytes(name);
                uint hash = HashUtf8(utf8, 0, utf8.Length);
                int type = (int)e;
                bool editorValid = type > 0 && e.ToString() == name && EventRouteTable.Route(e) != VirtualEventRoute.Settings;
                int slot = (int)(hash & (uint)mask);
                while (table[slot].Utf8 != null) slot = (slot + 1) & mask;
                table[slot] = new EventTypeEntry { Utf8 = utf8, Hash = hash, TypeId = type, EditorValid = editorValid };
            }
            return table;
        }

        private static uint HashUtf8(byte[] data, int start, int length)
        {
            uint h = 2166136261u;
            int end = start + length;
            for (int i = start; i < end; i++) h = (h ^ data[i]) * 16777619u;
            return h;
        }

        private static bool TryLookupEventType(byte[] data, int start, int length, out int type, out bool editorValid)
        {
            var table = EventTypeTable;
            int mask = table.Length - 1;
            uint h = HashUtf8(data, start, length);
            for (int slot = (int)(h & (uint)mask); ; slot = (slot + 1) & mask)
            {
                var entry = table[slot].Utf8;
                if (entry == null) { type = -1; editorValid = false; return false; }
                if (table[slot].Hash == h && entry.Length == length)
                {
                    int i = 0;
                    for (; i < length; i++) if (data[start + i] != entry[i]) break;
                    if (i == length)
                    {
                        type = table[slot].TypeId;
                        editorValid = table[slot].EditorValid;
                        return true;
                    }
                }
            }
        }

        private readonly Dictionary<string, LevelEventType> eventTypes = new(StringComparer.Ordinal);

        private bool ReadGeneral(bool decoration, bool append, int ordinal, out int id)
        {
            if (Peek() != '{') throw Error();
            CaptureValue(2);
            int nameStart = -1, nameLength = 0;
            string name = null;
            if (!Fields(out id, out nameStart, out nameLength) || !decoration && Spells(nameStart, nameLength, "Twirl"))
            {
                var data = (Dictionary<string, object>)ChartDraft.Parse(Utf8.GetString(scratch, 0, used)) ?? throw Error();
                id = data.TryGetValue("floor", out var f) ? (int)f : -1;
                if (!data.TryGetValue("eventType", out var t) || !(t is string text)) throw Error("Missing event type");
                name = text;
                if (!decoration && data.Count == 2 && f is int && name == "Twirl") return true;
            }
            if (append)
            {
                int type;
                if (name == null && TryLookupEventType(scratch, nameStart, nameLength, out type, out bool editorValid))
                {
                    if (draft.Extensions != null && !editorValid)
                        throw Error("Unsupported chart event " + Utf8.GetString(scratch, nameStart, nameLength));
                }
                else
                {
                    name ??= Utf8.GetString(scratch, nameStart, nameLength);
                    // Resolve extension names against the game's registered metadata on the main thread.
                    bool known = eventTypes.TryGetValue(name, out var e);
                    if (!known && Enum.TryParse(name, out e))
                    {
                        known = true;
                        if (eventTypes.Count < 256) eventTypes.Add(name, e);
                    }
                    type = known ? (int)e : -1;
                    if (draft.Extensions != null && (string.IsNullOrWhiteSpace(name) ||
                        known && (type <= 0 || e.ToString() != name || EventRouteTable.Route(e) == VirtualEventRoute.Settings)))
                        throw Error("Unsupported chart event " + name);
                }
                draft.Append(decoration ? draft.Decorations : draft.Actions,
                    new ActionRef { Length = used, Floor = id, Ordinal = ordinal, TypeId = type }, scratch);
            }
            return false;
        }

        // Finds the two fields in the captured row, which Skip has checked. False leaves an unusual row to the parser.
        private bool Fields(out int floor, out int nameStart, out int nameLength)
        {
            floor = -1;
            nameStart = -1;
            nameLength = 0;
            int depth = 0, want = 0;
            bool key = true;
            for (int i = 1; i < used - 1;)
            {
                byte c = scratch[i];
                if (c == '"')
                {
                    int first = ++i;
                    bool escaped = false;
                    for (; scratch[i] != '"'; i++)
                        if (scratch[i] == '\\') { escaped = true; i++; }
                    int n = i++ - first;
                    if (depth != 0) continue;
                    if (key)
                    {
                        if (escaped) return false;
                        key = false;
                        want = Spells(first, n, "floor") ? 1 : Spells(first, n, "eventType") ? 2 : 0;
                    }
                    else if (want != 0)
                    {
                        if (escaped || want == 1) return false;
                        nameStart = first;
                        nameLength = n;
                        want = 0;
                    }
                    continue;
                }
                if (depth == 0)
                {
                    if (c == ',')
                    {
                        if (want != 0) return false;
                        key = true;
                    }
                    else if (want == 1 && (c == '-' || (uint)(c - '0') <= 9))
                    {
                        int first = c == '-' ? ++i : i, value = 0;
                        for (; (uint)(scratch[i] - '0') <= 9 && i - first < 9; i++) value = value * 10 + scratch[i] - '0';
                        if (i == first || !WordEnd(scratch[i])) return false;
                        floor = c == '-' ? -value : value;
                        want = 0;
                        continue;
                    }
                    else if (want != 0 && (c is (byte)'{' or (byte)'[')) return false;
                }
                if (c is (byte)'{' or (byte)'[') depth++;
                else if (c is (byte)'}' or (byte)']') depth--;
                i++;
            }
            return want == 0 && nameStart >= 0;
        }

        private bool Spells(int first, int n, string word)
        {
            if (n != word.Length) return false;
            for (int i = 0; i < n; i++) if (scratch[first + i] != word[i]) return false;
            return true;
        }

        private int prev = -1, firstTwirl = -1;
        private bool other;

        private void TrackRow(int id, bool simple, int ordinal)
        {
            if (draft.Extensions != null)
            {
                if ((uint)id >= ordinals.Length) return;
                if (simple) draft.TwirlCount++;
                int prior = ordinals[id];
                if (prior == 0 && simple)
                {
                    ordinals[id] = checked(ordinal + 1);
                    draft.Toggle(id);
                    return;
                }
                if (prior > 0)
                {
                    draft.TwirlBits[id >> 6] &= ~(1UL << id);
                    draft.Presence[id >> 6] &= ~(1UL << id);
                    Promote(id, prior - 1);
                }
                ordinals[id] = -1;
                if (simple) Promote(id, ordinal);
                if (draft.Actions.Count > 1000000) throw Error("General action limit exceeded");
                return;
            }
            if (id < prev) unsorted = true;
            if (id != prev) { firstTwirl = -1; other = false; prev = id; }
            if (simple)
            {
                if (firstTwirl < 0) firstTwirl = ordinal;
                draft.TwirlCount++;
                draft.Toggle(id);
            }
            else other = true;
            if (other && firstTwirl >= 0) draft.Mixed[id] = firstTwirl;
        }

        private void Rows(bool decoration, HashSet<int> mixed)
        {
            if (!decoration) parsedActions = true;
            Expect('[');
            if (!More(']', true)) return;
            int ordinal = 0;
            if (mixed == null && LargeArray() && ParallelRows(decoration, ref ordinal)) return;
            do
            {
                int id = -1;
                if (end - pos < 256) LookAhead();
                bool simple = !decoration && SimpleTwirl(out id);
                if (!simple) simple = ReadGeneral(decoration, mixed == null, ordinal, out id);
                if (decoration)
                {
                    if (id < -1) throw Error("Invalid decoration floor");
                }
                else if (mixed == null) TrackRow(id, simple, ordinal);
                else if (simple && mixed.Remove(id)) draft.Mixed.Add(id, ordinal);
                ordinal = checked(ordinal + 1);
            } while (More(']'));
        }

        private void Promote(int floor, int ordinal) => draft.Actions.Add(new ActionRef
            { Floor = floor, Ordinal = ordinal, TypeId = (int)LevelEventType.Twirl });

        // Speculate only within the current buffer. Commit after both fields and the closing brace.
        private bool SimpleTwirl(out int id)
        {
            id = 0;
            int p = pos;
            if (!Match(ref p, "{")) return false;
            bool reversed = Match(ref p, "\"eventType\"");
            if (reversed && (!Match(ref p, ":") || !Match(ref p, "\"Twirl\"") || !Match(ref p, ","))) return false;
            if (!Match(ref p, "\"floor\"") || !Match(ref p, ":")) return false;
            White(ref p);
            if (p == end || (uint)(buffer[p] - '0') > 9) return false;
            bool zero = buffer[p] == '0';
            do
            {
                if (id >= 214748364) return false;
                id = id * 10 + buffer[p++] - '0';
            } while (!zero && p < end && (uint)(buffer[p] - '0') <= 9);
            if (!reversed && (!Match(ref p, ",") || !Match(ref p, "\"eventType\"") ||
                !Match(ref p, ":") || !Match(ref p, "\"Twirl\""))) return false;
            if (!Match(ref p, "}")) return false;
            pos = p;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void White(ref int p)
        {
            while (p < end && (buffer[p] == 32 || buffer[p] == 9 || buffer[p] == 13 || buffer[p] == 10)) p++;
        }

        private bool Match(ref int p, string token)
        {
            White(ref p);
            if (end - p < token.Length) return false;
            for (int i = 0; i < token.Length; i++)
                if (buffer[p + i] != token[i]) return false;
            p += token.Length;
            return true;
        }

        private object Record(int depth, int token)
        {
            if (Peek() != token) throw Error();
            CaptureValue(depth);
            return ChartDraft.Parse(Utf8.GetString(scratch, 0, used)) ?? throw Error();
        }

        private void CaptureValue(int depth)
        {
            start = pos;
            used = 0;
            Skip(depth);
            Capture();
            start = -1;
        }

        private void Skip(int depth, bool element = false)
        {
            int c = Peek();
            if (c == '[' || c == '{')
            {
                if (depth >= 512) throw Error("Nesting limit");
                int close = c == '[' ? ']' : '}';
                pos++;
                if (!More(close, true)) return;
                do
                {
                    if (c == '{')
                    {
                        Quoted();
                        Space();
                        Expect(':');
                        Space();
                    }
                    Skip(depth + 1, c == '[');
                } while (More(close));
                return;
            }
            if (c == '"') { Quoted(); return; }
            if (c == '-' || (uint)(c - '0') <= 9) { Number(false); return; }
            int n = 0;
            for (; !WordEnd(c); c = Peek())
            {
                if (n == number.Length) throw Error();
                number[n++] = (byte)c;
                pos++;
            }
            // MiniJSON takes a word such as NaN for null. In an array it also ends the list, which only MiniJSON can follow.
            if (n == 0 || element && !Spells(n, "null") && !Spells(n, "true") && !Spells(n, "false")) throw Error();
        }

        private bool Spells(int n, string word)
        {
            if (n != word.Length) return false;
            for (int i = 0; i < n; i++) if (number[i] != word[i]) return false;
            return true;
        }

        private void Quoted()
        {
            Expect('"');
            while (true)
            {
                int c = Peek();
                if (c < 0) throw Error();
                pos++;
                if (c == '"') return;
                if (c == '\\')
                {
                    int esc = Peek();
                    if (esc < 0) throw Error("Bad escape");
                    // MiniJSON drops an escape it does not know. The next round checks the bytes of a longer character.
                    if (esc >= 128) continue;
                    pos++;
                    if (esc == 'u')
                        for (int i = 0; i < 4; i++)
                        {
                            int h = Peek();
                            if ((uint)(h - '0') > 9 && (uint)((h | 32) - 'a') > 5) throw Error("Bad Unicode escape");
                            pos++;
                        }
                }
                else if (c >= 128)
                {
                    if (c < 194 || c > 244) throw Error("Invalid UTF-8");
                    int b = Peek();
                    if (c == 224 && b < 160 || c == 237 && b >= 160 || c == 240 && b < 144 || c == 244 && b >= 144)
                        throw Error("Invalid UTF-8");
                    for (int n = c < 224 ? 1 : c < 240 ? 2 : 3; n > 0; n--)
                    {
                        if ((Peek() & 192) != 128) throw Error("Invalid UTF-8");
                        pos++;
                    }
                }
            }
        }
    }
}
