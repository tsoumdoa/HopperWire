using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using GH_IO;
using GH_IO.Serialization;

namespace HopperWire
{
    internal enum FollowUpResult { None, Skipped, Unchanged, Saved }

    // What the follow-up needs from Grasshopper, kept small so the sequence can be checked without Rhino.
    internal interface ISaveHost
    {
        object Document { get; }
        string FilePath { get; }
        // Null when the file does not exist or cannot be read.
        (long WriteTicks, long Length)? Stamp(string path);
        bool IsModified { get; }
        // Object positions, to notice moves that raise no event.
        List<(Guid Id, PointF Pivot)> Layout { get; }
        // Returns true when it changed the document, which must then be marked as modified.
        bool UpdateWires();
        // Throws when an object cannot be serialized.
        void CheckSerializable();
        void Save();
    }

    // Grasshopper has no event before a save, so wires are updated just after one and saved once more.
    // This waits until the original save has returned: its caller may still be checking the document.
    internal sealed class SaveFollowUp
    {
        // One per file being written, so an autosave or backup cannot hide a save.
        private sealed class PendingWrite
        {
            public (long WriteTicks, long Length)? Before, Written, AtLastEdit;
            public List<(Guid Id, PointF Pivot)> Layout;
            public Func<bool> MatchesFile;
        }

        private readonly ISaveHost _host;
        private readonly Dictionary<string, PendingWrite> _pending = new Dictionary<string, PendingWrite>();
        private bool _saving;

        public SaveFollowUp(ISaveHost host) => _host = host;

        // Every save serializes the document, even an unmodified one. Snapshots, copies and undo do too,
        // but have no target file. This only notes the target; Run checks that it is the document's own
        // file and was really written. Returns true when Run should be scheduled.
        public bool ObserveWrite(GH_IWriter writer)
        {
            string path = writer.ArchiveLocation;
            var archive = (writer as GH_Chunk)?.Archive;
            return ObserveWrite(path, () => MatchesFile(path, archive));
        }

        // Grasshopper finishes populating the same archive after writing this component.
        // Compare that tree, without re-running any components or deserializing a replacement.
        private static bool MatchesFile(string path, GH_Archive archive)
        {
            if (archive == null) return false;
            string extension = Path.GetExtension(path);
            if (extension.Equals(".ghx", StringComparison.OrdinalIgnoreCase))
                return archive.Serialize_Xml() == File.ReadAllText(path);
            return extension.Equals(".gh", StringComparison.OrdinalIgnoreCase) &&
                archive.Serialize_Binary().SequenceEqual(File.ReadAllBytes(path));
        }

        internal bool ObserveWrite(string target, Func<bool> matchesFile)
        {
            if (_saving || string.IsNullOrEmpty(target)) return false;
            _pending[target] = new PendingWrite { Before = _host.Stamp(target), Layout = _host.Layout, MatchesFile = matchesFile };
            return true;
        }

        // Grasshopper clears the modified flag right after writing, so this is the file it wrote.
        public void ObserveClean()
        {
            var write = Current;
            if (write == null || write.Written != null) return;
            var stamp = _host.Stamp(_host.FilePath);
            if (stamp != null && stamp != write.Before)
            {
                write.Written = stamp;
                write.MatchesFile = null; // Release the host archive as soon as we have its stamp.
            }
        }

        // Some undo and redo actions change the document without marking it as modified.
        public void ObserveEdit()
        {
            foreach (var write in _pending) write.Value.AtLastEdit = _host.Stamp(write.Key);
        }

        // Looked up late: HopperCode sets the document's path after writing a new file.
        private PendingWrite Current =>
            _host.FilePath != null && _pending.TryGetValue(_host.FilePath, out var write) ? write : null;

        // HopperCode compares its transaction snapshot with the live document. Even a wire-only
        // edit would abandon the transaction. Older versions publish no marker.
        private bool InAgentTransaction =>
            AppDomain.CurrentDomain.GetData("tsoumdoa.hoppercode.active-transaction.v1") is WeakReference active &&
            ReferenceEquals(active.Target, _host.Document);

        public FollowUpResult Run()
        {
            if (_saving) return FollowUpResult.None;
            _saving = true;
            try
            {
                var write = Current;
                if (write == null) return FollowUpResult.None;
                string path = _host.FilePath;
                var saved = _host.Stamp(path);
                if (saved == null || saved == write.Before) return FollowUpResult.None;
                // Another program replaced the file. Saving an unmodified document raises no event to compare with.
                if (write.Written != null && saved != write.Written) return FollowUpResult.Skipped;
                // Edits made after the save belong to the user's next save, which updates wires too.
                // Dragging and HopperCode moves raise no event at first, so compare the layout as well.
                if (InAgentTransaction || _host.IsModified || write.AtLastEdit == saved || Moved(write.Layout, _host.Layout)) return FollowUpResult.Skipped;
                if (!_host.UpdateWires()) return FollowUpResult.Unchanged;
                _host.CheckSerializable();
                // Updating and serializing run other code, which may have edited or saved in the meantime.
                if (InAgentTransaction || !_host.IsModified || write.AtLastEdit == saved || Moved(write.Layout, _host.Layout) ||
                    _host.FilePath != path || _host.Stamp(path) != saved)
                    throw new InvalidOperationException("The document or its file changed during the update.");
                // An already-clean document raises no ModifiedChanged event. Its first observed
                // stamp could belong to a replacement. Only pay for verification on a real rewrite.
                if (write.Written == null && (!write.MatchesFile() || _host.Stamp(path) != saved))
                    throw new InvalidOperationException("The file no longer matches the saved document. Check the file before saving again.");
                _host.Save();
                return FollowUpResult.Saved;
            }
            finally
            {
                _saving = false;
                _pending.Clear();
            }
        }

        public static bool Moved(List<(Guid Id, PointF Pivot)> before, List<(Guid Id, PointF Pivot)> now)
        {
            if (before.Count != now.Count) return true;
            for (int i = 0; i < now.Count; i++)
            {
                PointF was = before[i].Pivot, pivot = now[i].Pivot;
                // Grasshopper rounds many positions down when it next lays objects out; that is not a move.
                var laidOut = new PointF((float)Math.Floor(was.X), (float)Math.Floor(was.Y));
                if (now[i].Id != before[i].Id || (pivot != was && pivot != laidOut)) return true;
            }
            return false;
        }

        // Grasshopper drops an object that fails to serialize and still reports a successful save.
        public static void RequireSerializable(GH_ISerializable document)
        {
            var archive = new GH_Archive();
            if (!archive.AppendObject(document, "Definition") || archive.MessageCount(false, false, true) > 0)
                throw new InvalidOperationException("Some objects could not be serialized.");
        }
    }
}
