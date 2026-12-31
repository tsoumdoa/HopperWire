using System;

namespace HopperWire
{
    internal enum FollowUpResult { None, Deferred, Unchanged, Saved }

    // What the follow-up needs from Grasshopper, kept small so the sequence can be checked without Rhino.
    internal interface ISaveHost
    {
        (string Path, long WriteTicks, long Length)? FileStamp { get; }
        bool IsModified { get; }
        // The document is on the canvas, and HopperWire is unlocked and still watching it.
        bool IsActive { get; }
        // Returns true when wire displays or managed-input records changed.
        bool UpdateWires();
        void Save();
    }

    // Turns an observed save into at most one more save. The work waits until the original save has
    // returned: its caller may still be comparing or closing the document inside the saved event.
    internal sealed class SaveFollowUp
    {
        private readonly ISaveHost _host;
        private (string Path, long WriteTicks, long Length)? _lastSavedFile;
        private bool _saving, _editedSinceSave;

        public bool Pending { get; private set; }

        public SaveFollowUp(ISaveHost host)
        {
            _host = host;
            _lastSavedFile = host.FileStamp;
        }

        // Called when the document becomes unmodified. Returns true for a new file stamp, meaning a save.
        public bool ObserveClean()
        {
            if (_saving) return false;
            var stamp = _host.FileStamp;
            if (stamp == null || stamp == _lastSavedFile) return false;
            _lastSavedFile = stamp;
            _editedSinceSave = false;
            Pending = true;
            return true;
        }

        // Undo, redo and HopperFormat change layout without setting the modified flag.
        public void ObserveUndoChange() => _editedSinceSave = true;

        public FollowUpResult Run()
        {
            if (!Pending || _saving) return FollowUpResult.None;
            Pending = false;
            // Never write newer edits, another tab's document, or over a file that changed since the save.
            if (_host.IsModified || !CanSave())
                return FollowUpResult.Deferred;
            if (!_host.UpdateWires()) return FollowUpResult.Unchanged;
            // Updating raises events, and the save service writes whichever document is active now.
            if (!_host.IsModified || !CanSave())
                throw new InvalidOperationException("The active document or its file changed during the update.");
            _saving = true;
            try
            {
                _host.Save();
                _lastSavedFile = _host.FileStamp;
                return FollowUpResult.Saved;
            }
            finally { _saving = false; }
        }

        private bool CanSave() => !_editedSinceSave && _host.IsActive && _host.FileStamp == _lastSavedFile;
    }
}
