using System;
using System.Collections.Generic;
using System.Drawing;
using GH_IO;
using GH_IO.Serialization;
using HopperWire;

internal static class SaveFollowUpChecks
{
    // Mirrors GH_Document: every save serializes first, writes the file, then clears the modified flag.
    private sealed class FakeDocument : ISaveHost
    {
        private int _layout, _wires;
        private readonly Dictionary<string, long> _files = new() { ["a.gh"] = 1, ["taken.gh"] = 1 };
        public readonly SaveFollowUp FollowUp;
        public string Path = "a.gh";
        public int Writes, Passes;
        public bool SaveFails, WiresFlap;
        public Action DuringUpdate, DuringTrial, DuringSave;
        public string Disk;

        public FakeDocument() => FollowUp = new SaveFollowUp(this);
        private bool _modified;
        public bool IsModified
        {
            get => _modified;
            set
            {
                bool changed = _modified != value;
                _modified = value;
                if (changed && !value) FollowUp.ObserveClean();
            }
        }
        public List<(Guid Id, PointF Pivot)> Layout => new() { (Guid.Empty, new PointF(_layout, 0)) };
        public string Content => _layout + "/" + _wires;
        public bool Clean => !IsModified && Disk == Content;
        public string FilePath => Path;
        public object Document => this;
        public (long WriteTicks, long Length)? Stamp(string path) =>
            _files.TryGetValue(path, out long ticks) ? (ticks, 100) : ((long, long)?)null;

        public void Move() { _layout++; IsModified = true; }
        // Undo, redo and HopperFormat record or replay undo without marking the document as modified.
        public void Format() { _layout++; FollowUp.ObserveEdit(); }
        // A drag in progress and HopperCode's moveComponent raise no event at all.
        public void MoveSilently() => _layout++;
        // Copying, undo and HopperCode snapshots serialize without a target file.
        public void Snapshot() => FollowUp.ObserveWrite(null, () => false);
        // Autosave and backups write other files; a save writes the document's own.
        public void WriteTo(string path)
        {
            long written = _files.GetValueOrDefault(path) + 1;
            FollowUp.ObserveWrite(path, () => _files[path] == written);
            if (SaveFails) throw new InvalidOperationException("Save cancelled");
            Touch(path);
        }
        public void Touch(string path) => _files[path] = _files.GetValueOrDefault(path) + 1;

        public bool UpdateWires()
        {
            Passes++;
            if (_wires == _layout && !WiresFlap) return false;
            _wires = _layout;
            IsModified = true;
            DuringUpdate?.Invoke();
            return true;
        }

        public void CheckSerializable() => DuringTrial?.Invoke();

        public void Save()
        {
            WriteTo(Path);
            Writes++;
            Disk = Content;
            IsModified = false;
            DuringSave?.Invoke();
        }
    }

    public static void Run(Action<bool, string> check)
    {
        var doc = new FakeDocument();
        doc.Move();
        check(doc.FollowUp.Run() == FollowUpResult.None && doc.Passes == 0, "Moving objects schedules nothing");
        string before = doc.Content;
        doc.Save();
        check(doc.Content == before && doc.Writes == 1 && doc.Passes == 0, "Nothing changes inside the original save");
        check(doc.FollowUp.Run() == FollowUpResult.Saved && doc.Writes == 2 && doc.Clean,
            "A changed layout is saved once more and ends clean");
        check(doc.FollowUp.Run() == FollowUpResult.None && doc.Writes == 2, "The follow-up does not follow itself");

        doc.Save();
        check(doc.FollowUp.Run() == FollowUpResult.Unchanged && doc.Writes == 3 && doc.Clean, "Current wires need no second write");

        doc.Format();
        doc.Save();
        check(doc.FollowUp.Run() == FollowUpResult.Saved && doc.Writes == 5 && doc.Clean,
            "Saving a clean document after Format or undo updates wires too");

        doc.WiresFlap = true;
        doc.Save();
        doc.FollowUp.Run();
        doc.FollowUp.Run();
        check(doc.Writes == 7, "Wires that never settle still cost one extra write per save");

        doc = new FakeDocument();
        doc.Format();
        doc.Snapshot();
        doc.Touch("a.gh");
        check(doc.FollowUp.Run() == FollowUpResult.None && doc.Passes == 0 && doc.Writes == 0 && !doc.IsModified,
            "A snapshot, copy or undo is not a save, even if the file changes elsewhere");
        doc.WriteTo("autosave.gh");
        check(doc.FollowUp.Run() == FollowUpResult.None && doc.Passes == 0 && doc.Writes == 0, "Autosave and backups are not saves");
        doc.FollowUp.ObserveWrite(doc.Path, () => false);
        check(doc.FollowUp.Run() == FollowUpResult.None && doc.Passes == 0, "A save that never wrote its file is not followed up");
        doc.WriteTo("autosave.gh");
        doc.Save();
        doc.WriteTo("autosave.gh");
        check(doc.FollowUp.Run() == FollowUpResult.Saved && doc.Clean, "Autosaves around a save do not hide it");
        doc.Path = null;
        doc.WriteTo("cluster-host.gh");
        check(doc.FollowUp.Run() == FollowUpResult.None, "A document without its own file has nothing to follow up");

        doc = new FakeDocument();
        doc.Format();
        doc.Path = "taken.gh";
        doc.SaveFails = true;
        try { doc.Save(); } catch (InvalidOperationException) { }
        check(doc.FollowUp.Run() == FollowUpResult.None && doc.Passes == 0, "A failed Save As onto an existing file is not a save");

        // HopperCode: snapshot, commit an undo record, save, then snapshot again to compare.
        doc = new FakeDocument();
        doc.Snapshot();
        doc.Format();
        doc.Save();
        doc.Snapshot();
        check(doc.FollowUp.Run() == FollowUpResult.Saved && doc.Writes == 2 && doc.Clean,
            "Snapshots and a commit around an automated save do not hide it");

        doc = new FakeDocument();
        doc.Move();
        doc.Path = "b.gh";
        doc.Save();
        check(doc.FollowUp.Run() == FollowUpResult.Saved && doc.Writes == 2 && doc.Clean, "Save As follows the new path");

        // A new agent transaction can start after the initial write but before idle.
        const string key = "tsoumdoa.hoppercode.active-transaction.v1";
        try
        {
            doc = new FakeDocument();
            doc.Move();
            doc.Save();
            AppDomain.CurrentDomain.SetData(key, new WeakReference(doc));
            check(doc.FollowUp.Run() == FollowUpResult.Skipped && doc.Passes == 0 && doc.Writes == 1 && doc.Clean,
                "The idle save must not change or end an agent transaction");
            var other = new FakeDocument();
            other.Move();
            other.Save();
            check(other.FollowUp.Run() == FollowUpResult.Saved && other.Clean, "A transaction in another tab does not interfere");
            AppDomain.CurrentDomain.SetData(key, null);
            doc.Save();
            check(doc.FollowUp.Run() == FollowUpResult.Saved && doc.Clean, "A later save catches up after the transaction");
            doc.Move();
            doc.Save();
            doc.DuringTrial = () => AppDomain.CurrentDomain.SetData(key, new WeakReference(doc));
            check(Refused(doc) && doc.Writes == 4 && doc.IsModified, "A transaction started during serialization blocks the write");
        }
        finally { AppDomain.CurrentDomain.SetData(key, null); }

        doc = new FakeDocument();
        doc.Move();
        doc.Save();
        doc.FollowUp.ObserveEdit();
        check(doc.FollowUp.Run() == FollowUpResult.Skipped && doc.Passes == 0 && doc.Writes == 1,
            "Undo before idle cancels the follow-up even if it did not move any objects or mark the document dirty");

        // HopperCode's saveAs writes the new file before setting the document's path.
        doc = new FakeDocument();
        doc.Format();
        doc.WriteTo("c.gh");
        doc.Path = "c.gh";
        check(doc.FollowUp.Run() == FollowUpResult.Saved && doc.Writes == 1 && doc.Clean, "An automated Save As is followed up");

        foreach (var pending in new[] { "autosave.gh", "backup.gh", "a.gh" })
        {
            doc = new FakeDocument();
            doc.Format();
            doc.WriteTo(pending);
            doc.WriteTo("c.gh");
            doc.Path = "c.gh";
            check(doc.FollowUp.Run() == FollowUpResult.Saved && doc.Writes == 1 && doc.Clean,
                "A pending write to " + pending + " does not hide an automated Save As");
        }

        doc = new FakeDocument();
        doc.Move();
        doc.Save();
        doc.Touch("a.gh");
        check(doc.FollowUp.Run() == FollowUpResult.Skipped && doc.Writes == 1 && doc.Passes == 0 && !doc.IsModified,
            "A file replaced by another program after the save is left alone");
        doc.Move();
        doc.Save();
        check(doc.FollowUp.Run() == FollowUpResult.Saved && doc.Clean, "The next save is followed up again");

        doc = new FakeDocument();
        doc.Format();
        doc.Save();
        doc.Touch(doc.Path);
        check(Refused(doc) && doc.Writes == 1 && doc.IsModified,
            "A replacement before idle is left alone even if saving a clean document raised no change event");

        foreach (string extension in new[] { ".gh", ".ghx" })
        {
            var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + extension);
            try
            {
                foreach (bool replace in new[] { false, true })
                {
                    doc = new FakeDocument { Path = file };
                    doc.Format();
                    var archive = new GH_Archive { Path = file };
                    var root = archive.CreateTopLevelNode("Definition");
                    doc.FollowUp.ObserveWrite(root.CreateChunk("Container"));
                    root.SetString("AfterWire", "original");
                    if (extension == ".gh") System.IO.File.WriteAllBytes(file, archive.Serialize_Binary());
                    else System.IO.File.WriteAllText(file, archive.Serialize_Xml());
                    doc.Touch(file);
                    if (replace)
                    {
                        System.IO.File.WriteAllText(file, "replacement");
                        check(Refused(doc) && doc.Writes == 0 && doc.IsModified,
                            extension + " replacement prevents a second save");
                    }
                    else check(doc.FollowUp.Run() == FollowUpResult.Saved && doc.Clean,
                        extension + " clean save uses the completed archive");
                }
            }
            finally { System.IO.File.Delete(file); }
        }

        // On a case-sensitive disk these are two files.
        doc = new FakeDocument();
        doc.Format();
        doc.WriteTo("A.gh");
        check(doc.FollowUp.Run() == FollowUpResult.None && doc.Passes == 0, "A path that differs only in case is another file");

        doc = new FakeDocument();
        for (int i = 0; i < 3; i++) { doc.Move(); doc.Save(); }
        check(doc.FollowUp.Run() == FollowUpResult.Saved && doc.Passes == 1 && doc.Writes == 4, "Rapid saves share one follow-up");

        foreach (Action<FakeDocument> edit in new Action<FakeDocument>[] { d => d.Move(), d => d.Format(), d => d.MoveSilently() })
        {
            doc = new FakeDocument();
            doc.Move();
            doc.Save();
            edit(doc);
            string saved = doc.Disk;
            check(doc.FollowUp.Run() == FollowUpResult.Skipped && doc.Writes == 1 && doc.Passes == 0 && doc.Disk == saved,
                "Edits made after the save are left for the user to save");
            doc.Save();
            check(doc.FollowUp.Run() == FollowUpResult.Saved && doc.Clean, "The next save catches up");
        }

        foreach (var (interfere, writes) in new (Action<FakeDocument>, int)[] {
            (d => d.Format(), 1), (d => d.MoveSilently(), 1), (d => d.Touch("a.gh"), 1), (d => d.Path = "b.gh", 1), (d => d.Save(), 2) })
        {
            doc = new FakeDocument();
            doc.Move();
            doc.Save();
            var current = doc;
            doc.DuringUpdate = () => interfere(current);
            check(Refused(doc) && doc.Writes == writes && doc.IsModified == (writes == 1),
                "An edit or file change during the update stops the second write without hiding it");

            doc = new FakeDocument();
            doc.Move();
            doc.Save();
            var trial = doc;
            doc.DuringTrial = () => interfere(trial);
            check(Refused(doc) && doc.Writes == writes && doc.IsModified == (writes == 1),
                "An edit or file change during the trial serialization stops the second write too");
        }

        doc = new FakeDocument();
        doc.Move();
        doc.Save();
        doc.SaveFails = true;
        check(Refused(doc) && doc.IsModified && doc.Writes == 1, "A failed second save leaves the document modified");
        check(doc.FollowUp.Run() == FollowUpResult.None, "A failed second save is not retried");
        doc.SaveFails = false;
        doc.Save();
        check(doc.FollowUp.Run() == FollowUpResult.Unchanged && doc.Clean, "The next save recovers");

        doc = new FakeDocument();
        doc.Move();
        doc.Save();
        doc.MoveSilently();
        doc.SaveFails = true;
        try { doc.Save(); } catch (InvalidOperationException) { }
        doc.SaveFails = false;
        check(doc.FollowUp.Run() == FollowUpResult.None && doc.Writes == 1 && doc.Passes == 0,
            "A failed repeat save does not let the follow-up save a later move");

        var id = Guid.NewGuid();
        List<(Guid, PointF)> At(float x) => new() { (id, new PointF(x, -0.5f)) };
        check(!SaveFollowUp.Moved(At(100.25f), At(100.25f)) &&
            !SaveFollowUp.Moved(At(100.25f), new() { (id, new PointF(100, -1)) }), "Native layout rounding is not a move");
        check(SaveFollowUp.Moved(At(100.25f), At(100.75f)), "A move within one pixel is a move");
        check(SaveFollowUp.Moved(At(100), new()) && SaveFollowUp.Moved(At(100), new() { (Guid.NewGuid(), new PointF(100, -0.5f)) }),
            "Added, removed or replaced objects are a change");

        // Another plugin that saves in response to our save cannot start a loop.
        doc = new FakeDocument();
        doc.Move();
        doc.Save();
        var target = doc;
        doc.DuringSave = () => { target.DuringSave = null; target.Save(); };
        doc.FollowUp.Run();
        check(doc.FollowUp.Run() == FollowUpResult.None && doc.Writes == 3 && doc.Clean, "Saves nested in the follow-up are ignored");

        SaveFollowUp.RequireSerializable(new TargetProbe());
        bool refused = false;
        try { SaveFollowUp.RequireSerializable(new FailingObject()); }
        catch (InvalidOperationException) { refused = true; }
        check(refused, "An object that cannot be serialized stops the second write");

        // The real archive tells a component which file it is being written to.
        var probe = new TargetProbe();
        new GH_Archive().AppendObject(probe, "Definition");
        check(string.IsNullOrEmpty(probe.Target), "A snapshot archive has no target");
        new GH_Archive { Path = "a.gh" }.AppendObject(probe, "Definition");
        check(probe.Target == "a.gh", "A save archive names its target, also inside nested objects");
    }

    // Mirrors GH_Document.Write: it drops the object, records an error and still succeeds.
    private sealed class FailingObject : GH_ISerializable
    {
        public bool Read(GH_IReader reader) => true;
        public bool Write(GH_IWriter writer)
        {
            writer.CreateChunk("Objects").AddMessage("Failed to serialize", GH_Message_Type.error);
            return true;
        }
    }

    private sealed class TargetProbe : GH_ISerializable
    {
        public string Target;
        public bool Read(GH_IReader reader) => true;
        public bool Write(GH_IWriter writer)
        {
            Target = writer.CreateChunk("Object").CreateChunk("Container").ArchiveLocation;
            return true;
        }
    }

    private static bool Refused(FakeDocument doc)
    {
        try { doc.FollowUp.Run(); }
        catch (InvalidOperationException) { return true; }
        return false;
    }
}
