using System;

namespace HopperWire
{
    internal enum FollowUpResult { None, Skipped, Unchanged, Saved }

    // What the follow-up needs from Grasshopper, kept small so the sequence can be checked without Rhino.
    internal interface ISaveHost
    {
        string FilePath { get; }
        // Null when the file does not exist or cannot be read.
        (long WriteTicks, long Length)? Stamp(string path);
        bool IsModified { get; }
        // Returns true when it changed the document, which must then be marked as modified.
        bool UpdateWires();
        void Save();
    }

    // Grasshopper has no event before a save, so wires are updated just after one and saved once more.
    // This waits until the original save has returned: its caller may still be checking the document.
    internal sealed class SaveFollowUp
    {
        private readonly ISaveHost _host;
        private string _target;
        private (long WriteTicks, long Length)? _beforeWrite, _written, _atLastEdit;
        private bool _saving;

        public SaveFollowUp(ISaveHost host) => _host = host;

        // Every save serializes the document, even an unmodified one. Snapshots, copies and undo do too,
        // but have no target file. This only notes the target; Run checks that it is the document's own
        // file and was really written. Returns true when Run should be scheduled.
        public bool ObserveWrite(string target)
        {
            if (_saving || string.IsNullOrEmpty(target)) return false;
            if (target == _target)
            {
                _written = null; // Saved again before Run: keep the first note, expect a newer file.
                return false;
            }
            // Do not let an autosave or backup replace a save.
            if (_target != null && target != _host.FilePath) return false;
            _target = target;
            _beforeWrite = _host.Stamp(target);
            _written = _atLastEdit = null;
            return true;
        }

        // Grasshopper clears the modified flag right after writing, so this is the file it wrote.
        public void ObserveClean()
        {
            if (_target == null || _written != null || _target != _host.FilePath) return;
            var stamp = _host.Stamp(_target);
            if (stamp != _beforeWrite) _written = stamp;
        }

        // Undo, redo and HopperFormat change layout without marking the document as modified.
        public void ObserveEdit()
        {
            if (_target != null) _atLastEdit = _host.Stamp(_target);
        }

        public FollowUpResult Run()
        {
            if (_target == null || _saving) return FollowUpResult.None;
            try
            {
                var saved = _host.Stamp(_target);
                if (saved == null || saved == _beforeWrite || _target != _host.FilePath) return FollowUpResult.None;
                // Another program replaced the file. Saving an unmodified document raises no event to compare
                // with; Grasshopper's own overwrite warning covers that case in Save.
                if (_written != null && saved != _written) return FollowUpResult.Skipped;
                // Edits made after the save belong to the user's next save, which updates wires too.
                if (_host.IsModified || _atLastEdit == saved) return FollowUpResult.Skipped;
                if (!_host.UpdateWires()) return FollowUpResult.Unchanged;
                // Updating raises events, so other code may have edited or saved in the meantime.
                if (!_host.IsModified || _atLastEdit == saved ||
                    _host.Stamp(_target) != saved || _target != _host.FilePath)
                    throw new InvalidOperationException("The document or its file changed during the update.");
                _saving = true;
                _host.Save();
                return FollowUpResult.Saved;
            }
            finally
            {
                _saving = false;
                _target = null;
            }
        }
    }
}
