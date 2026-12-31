using System;
using System.Collections.Generic;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Undo;
using HopperWire;

internal static class SaveFollowUpChecks
{
    // Mirrors GH_Document: ModifiedChanged is raised synchronously and only when the flag flips.
    private sealed class FakeDocument : ISaveHost
    {
        private bool _modified;
        private int _layout;
        public SaveFollowUp FollowUp;
        public string Path = "a.gh";
        public int Writes, Passes, WiresFor;
        public bool SaveFails, StyleFlaps;
        public long DiskTicks = 1;
        public Action DuringUpdate;

        public FakeDocument() { FollowUp = new SaveFollowUp(this); }

        public (string Path, long WriteTicks, long Length)? FileStamp =>
            Path == null ? ((string, long, long)?)null : (Path, DiskTicks, 100);
        public bool IsActive { get; set; } = true;
        public bool IsModified
        {
            get => _modified;
            set
            {
                if (_modified == value) return;
                _modified = value;
                if (!value) FollowUp.ObserveClean();
            }
        }
        public string Content => _layout + "/" + WiresFor;
        public string Disk { get; private set; }

        public void Move() { _layout++; IsModified = true; }
        // HopperFormat and native undo/redo change layout without marking the document modified.
        public void MoveWithoutDirtyFlag()
        {
            _layout++;
            FollowUp.ObserveUndoChange();
        }

        public bool UpdateWires()
        {
            Passes++;
            if (WiresFor == _layout && !StyleFlaps) return false;
            WiresFor = _layout;
            IsModified = true;
            DuringUpdate?.Invoke();
            return true;
        }

        public void Save()
        {
            if (SaveFails) throw new InvalidOperationException("Save cancelled");
            Writes++;
            DiskTicks++;
            Disk = Content;
            IsModified = false;
        }

        // HopperCode writes quietly, clears the flag, then rejects content changed by a callback.
        public bool AutomatedSave()
        {
            string before = Content;
            Save();
            return before == Content;
        }
    }

    public static void Run(Action<bool, string> check)
    {
        var doc = new FakeDocument();
        doc.Move();
        check(doc.Writes == 0 && doc.Passes == 0, "Moving objects neither processes nor writes");
        check(doc.AutomatedSave(), "An automated save sees no wire changes inside its own save");
        check(doc.Writes == 1 && doc.Passes == 0 && doc.FollowUp.Pending, "The update waits for the save to return");
        check(doc.FollowUp.Run() == FollowUpResult.Saved && doc.Writes == 2 && doc.Passes == 1,
            "A changed layout causes exactly one follow-up write");
        check(!doc.IsModified && doc.Disk == doc.Content, "The follow-up leaves the file current and the document clean");
        check(doc.FollowUp.Run() == FollowUpResult.None && doc.Writes == 2, "The follow-up save does not request another");

        doc.IsModified = true;
        doc.Save();
        check(doc.FollowUp.Run() == FollowUpResult.Unchanged && doc.Writes == 3 && !doc.IsModified,
            "An unchanged layout adds no write");

        doc.IsModified = true;
        doc.IsModified = false;
        check(!doc.FollowUp.Pending, "Clearing the flag without writing the file is not a save");

        doc.StyleFlaps = true;
        doc.IsModified = true;
        doc.Save();
        doc.FollowUp.Run();
        doc.FollowUp.Run();
        check(doc.Writes == 5, "Even a pass that always reports changes writes once per save");

        doc = new FakeDocument();
        for (int i = 0; i < 3; i++) { doc.Move(); doc.Save(); }
        check(doc.FollowUp.Run() == FollowUpResult.Saved && doc.Passes == 1 && doc.Writes == 4,
            "Rapid saves share one follow-up");

        // Tab switch, including save-then-activate in one automated operation.
        doc = new FakeDocument();
        doc.Move();
        doc.Save();
        doc.IsActive = false;
        check(doc.FollowUp.Run() == FollowUpResult.Deferred && doc.Writes == 1 && doc.Passes == 0 && !doc.IsModified,
            "Leaving the tab keeps the saved document clean and untouched");
        doc.IsActive = true;
        check(doc.FollowUp.Run() == FollowUpResult.None && doc.Writes == 1, "Returning to the tab does not write by itself");
        doc.UpdateWires();
        check(doc.WiresFor == 1 && doc.Writes == 1 && doc.IsModified, "Refresh applies the deferred layout without writing");
        doc.Save();
        check(doc.FollowUp.Run() == FollowUpResult.Unchanged && doc.Writes == 2, "Saving after Refresh writes once");

        doc = new FakeDocument();
        doc.Move();
        doc.Save();
        doc.Move();
        string saved = doc.Disk;
        check(doc.FollowUp.Run() == FollowUpResult.Deferred && doc.Writes == 1 && doc.Disk == saved && doc.IsModified,
            "Edits made after the save are not written for the user");

        doc = new FakeDocument();
        doc.Move();
        doc.Save();
        doc.MoveWithoutDirtyFlag();
        check(doc.FollowUp.Run() == FollowUpResult.Deferred && doc.Writes == 1 && doc.Passes == 0,
            "Formatting or undoing after the save is not written either");
        doc.Move();
        doc.Save();
        check(doc.FollowUp.Run() == FollowUpResult.Saved, "The next save includes those edits and is followed up");

        // Callbacks raised by the update itself can switch tabs, save, or replace the file.
        foreach (var (interfere, writes) in new (Action<FakeDocument>, int)[] {
            (d => d.IsActive = false, 1), (d => d.DiskTicks++, 1), (d => d.Path = "b.gh", 1), (d => d.Save(), 2) })
        {
            doc = new FakeDocument();
            doc.Move();
            doc.Save();
            var current = doc;
            doc.DuringUpdate = () => interfere(current);
            bool refused = false;
            try { doc.FollowUp.Run(); }
            catch (InvalidOperationException) { refused = true; }
            check(refused && doc.Writes == writes, "A change of target during the update stops the follow-up write");
        }

        doc = new FakeDocument();
        doc.Move();
        doc.Save();
        doc.DiskTicks++;
        check(doc.FollowUp.Run() == FollowUpResult.Deferred && doc.Writes == 1, "A file changed by someone else is not overwritten");

        doc = new FakeDocument();
        doc.Move();
        doc.Path = "b.gh";
        doc.Save();
        check(doc.FollowUp.Run() == FollowUpResult.Saved && doc.Writes == 2, "Save As follows the new path");

        doc = new FakeDocument { Path = null };
        doc.IsModified = true;
        doc.IsModified = false;
        check(!doc.FollowUp.Pending, "A document without a file has nothing to follow up");

        doc = new FakeDocument();
        doc.Move();
        doc.Save();
        doc.SaveFails = true;
        bool threw = false;
        try { doc.FollowUp.Run(); }
        catch (InvalidOperationException) { threw = true; }
        check(threw && doc.IsModified && doc.Writes == 1, "A failed follow-up reports and leaves the document modified");
        check(doc.FollowUp.Run() == FollowUpResult.None, "A failed follow-up is not retried");
        doc.SaveFails = false;
        doc.Save();
        check(doc.FollowUp.Run() == FollowUpResult.Unchanged && doc.Writes == 2, "The next save after a failure recovers");

        // Known host limit: no dirty flag means no event, so only Refresh can notice.
        doc = new FakeDocument();
        doc.MoveWithoutDirtyFlag();
        doc.Save();
        check(!doc.FollowUp.Pending && doc.WiresFor == 0, "Saving a clean document after Format or undo raises no event");
        check(doc.UpdateWires() && doc.Writes == 1, "Refresh updates wires after Format or undo without writing");

        var batch = new WireUndoBatch();
        var records = new List<GH_UndoRecord>();
        batch.Push(records.Add);
        check(records.Count == 0, "A pass without changes adds no undo step");
        for (int i = 0; i < 3; i++)
        {
            var param = new Param_Number();
            batch.Capture(param);
            param.WireDisplay = GH_ParamWireDisplay.hidden;
        }
        batch.Push(records.Add);
        batch.Push(records.Add);
        check(records.Count == 1 && records[0].ActionCount == 3, "One pass over several inputs is one undo step");
    }
}
