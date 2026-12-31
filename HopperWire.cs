using System;
using System.Drawing;
using System.IO;
using GH_IO.Serialization;
using Grasshopper.Kernel;

namespace HopperWire
{
    public class HopperWire : GH_Component
    {
        private const double DefaultFaint = 800;
        private const double DefaultHidden = 1500;
        private const double DefaultGrid = 200;
        private WireMonitor _monitor;
        private readonly WireDisplayState _displayState = new WireDisplayState();
        private GH_Document _monitorDocument;
        private GH_Document _document;
        private SaveFollowUp _followUp;
        private double _lastFaint = DefaultFaint, _lastHidden = DefaultHidden, _lastGrid = DefaultGrid;
        private bool _lastDebug, _lastRefresh, _autoUpdate, _processing;
        private string _processError, _deferred;
        private const string ControllerConflict = "Multiple unlocked HopperWire components: lock or remove extras to resume wire updates.";

        public HopperWire() : base("Hopper Wire", "HopperWire",
            "Manage wire display by length and canvas layout", "Params", "Util") { }

        protected override void RegisterInputParams(GH_InputParamManager p)
        {
            p.AddNumberParameter("Faint Threshold", "Faint", "Faint above this canvas length; connections at or below it prevent ordinary hiding on their input", GH_ParamAccess.item, DefaultFaint);
            p.AddNumberParameter("Hidden Threshold", "Hidden", "Hide above this canvas length unless the input has a nearby connection; crossing X = 0 or Y = 0 always hides", GH_ParamAccess.item, DefaultHidden);
            p.AddNumberParameter("Spatial Grid Size", "Grid", "Cell size for crossing detection", GH_ParamAccess.item, DefaultGrid);
            p.AddBooleanParameter("Auto Update", "Auto", "Check for layout changes when the document is saved", GH_ParamAccess.item, true);
            p.AddBooleanParameter("Refresh", "Refresh", "Toggle false to true to update", GH_ParamAccess.item, false);
            p.AddBooleanParameter("Debug", "Debug", "Include detailed processing messages", GH_ParamAccess.item, false);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager p)
        {
            p.AddTextParameter("Status", "Status", "Wire monitor status", GH_ParamAccess.item);
            p.AddTextParameter("Log", "Log", "Debug log", GH_ParamAccess.item);
        }

        // A save callback may have added a message after the last expiry; do not carry it into this solve.
        protected override void BeforeSolveInstance() => ClearRuntimeMessages();

        protected override void SolveInstance(IGH_DataAccess da)
        {
            double faint = DefaultFaint, hidden = DefaultHidden, grid = DefaultGrid;
            bool auto = true, refresh = false, debug = false;
            da.GetData(0, ref faint);
            da.GetData(1, ref hidden);
            da.GetData(2, ref grid);
            da.GetData(3, ref auto);
            da.GetData(4, ref refresh);
            da.GetData(5, ref debug);
            if (!Finite(faint) || faint < 0 || !Finite(hidden) || hidden < faint ||
                !Finite(grid) || (float)grid <= 0 || grid > float.MaxValue)
            {
                _autoUpdate = false;
                Unsubscribe();
                const string message = "Use finite thresholds with 0 <= Faint <= Hidden and a positive grid size.";
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, message);
                da.SetData(0, message);
                da.SetData(1, "");
                return;
            }
            var doc = OnPingDocument();
            if (doc == null)
            {
                da.SetData(0, "No document");
                da.SetData(1, "");
                return;
            }
            bool settingsChanged = faint != _lastFaint || hidden != _lastHidden ||
                                   grid != _lastGrid || debug != _lastDebug;
            bool autoChanged = auto != _autoUpdate;
            bool refreshTriggered = refresh && !_lastRefresh;
            _lastFaint = faint; _lastHidden = hidden; _lastGrid = grid;
            _lastDebug = debug; _lastRefresh = refresh; _autoUpdate = auto;

            // Keep tracking managed targets while settings change.
            bool newMonitor = _monitor == null || _monitorDocument != doc;
            if (newMonitor)
            {
                _monitor?.Dispose();
                if (_monitorDocument != null && _monitorDocument != doc) _displayState.Clear();
                _monitor = new WireMonitor(doc, faint, hidden, (float)grid, debug, auto, _displayState);
                _monitorDocument = doc;
            }
            else if (settingsChanged || autoChanged)
                _monitor.UpdateSettings(faint, hidden, (float)grid, debug, auto);

            if (auto) Subscribe(doc);
            else Unsubscribe();
            // Stay subscribed during conflicts so the next save can resume after they are resolved.
            bool wasConflict = _processError == ControllerConflict;
            if (HasControllerConflict(doc))
            {
                _processError = ControllerConflict;
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, ControllerConflict);
                da.SetData(0, ControllerConflict);
                da.SetData(1, "");
                return;
            }
            if (wasConflict) _processError = null;
            if (settingsChanged || refreshTriggered || (auto && (newMonitor || autoChanged || wasConflict)))
                Process(doc, false);
            ShowMessage();
            da.SetData(0, _processError == null
                ? _deferred ?? $"Processed {_monitor.WireCount} wires, {_monitor.ModifiedCount} changed" +
                  (auto ? " (Auto update ON)" : "")
                : $"Error: {_processError}");
            da.SetData(1, _monitor.DebugLog);
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        private static bool HasControllerConflict(GH_Document doc)
        {
            int count = 0;
            foreach (var obj in doc.Objects)
                if (obj is HopperWire controller && !controller.Locked && ++count > 1)
                    return true;
            return false;
        }

        public override bool Write(GH_IWriter writer)
        {
            _displayState.Write(writer);
            return base.Write(writer);
        }

        public override bool Read(GH_IReader reader)
        {
            Unsubscribe();
            _monitor?.Dispose();
            _monitor = null;
            _monitorDocument = null;
            _processError = _deferred = null;
            _displayState.Read(reader);
            return base.Read(reader);
        }

        private void Subscribe(GH_Document doc)
        {
            if (_document != doc)
            {
                Unsubscribe();
                _document = doc;
                _followUp = new SaveFollowUp(new SaveHost(this, doc));
                doc.ModifiedChanged += OnModifiedChanged;
                doc.UndoStateChanged += OnUndoStateChanged;
            }
        }

        private void Unsubscribe()
        {
            if (_document != null)
            {
                _document.ModifiedChanged -= OnModifiedChanged;
                _document.UndoStateChanged -= OnUndoStateChanged;
                Rhino.RhinoApp.Idle -= OnIdle;
            }
            _document = null;
            _followUp = null;
        }

        private void OnModifiedChanged(object sender, GH_DocModifiedEventArgs e)
        {
            var doc = sender as GH_Document;
            if (e.Modified || !_autoUpdate || _processing ||
                doc == null || doc != _document || doc != OnPingDocument()) return;
            // This event is raised inside the save, before its caller has finished with the document.
            if (_followUp.ObserveClean()) Rhino.RhinoApp.Idle += OnIdle;
        }

        private void OnUndoStateChanged(object sender, GH_DocUndoEventArgs e) => _followUp?.ObserveUndoChange();

        private void OnIdle(object sender, EventArgs e)
        {
            Rhino.RhinoApp.Idle -= OnIdle;
            var doc = _document;
            if (doc == null || !_autoUpdate || doc != OnPingDocument()) return;
            try
            {
                // Run even while locked so the save is not left pending, but stay silent.
                if (_followUp.Run() != FollowUpResult.Deferred || Locked) return;
                _processError = null;
                _deferred = "Wire layout not checked: the document changed or was no longer active after saving. Use Refresh to update.";
                ScheduleOutputs(doc);
            }
            catch (Exception ex) { ReportSaveError(doc, ex); }
        }

        private sealed class SaveHost : ISaveHost
        {
            private readonly HopperWire _owner;
            private readonly GH_Document _doc;

            public SaveHost(HopperWire owner, GH_Document doc)
            {
                _owner = owner;
                _doc = doc;
            }

            public (string Path, long WriteTicks, long Length)? FileStamp => GetFileStamp(_doc);
            public bool IsModified => _doc.IsModified;
            public bool IsActive => !_owner.Locked && _owner._document == _doc &&
                Grasshopper.Instances.ActiveCanvas?.Document == _doc;

            public bool UpdateWires() => _owner.Process(_doc, true) &&
                (_owner._monitor.ModifiedCount > 0 || _owner._monitor.HasStateChanges);

            public void Save()
            {
                var grasshopper = Rhino.RhinoApp.GetPlugInObject("Grasshopper")
                    as Grasshopper.Plugin.GH_RhinoScriptInterface;
                if (grasshopper == null) throw new InvalidOperationException("Grasshopper save service is unavailable.");
                if (!grasshopper.SaveDocument())
                    throw new InvalidOperationException("Grasshopper did not save the document.");
            }
        }

        private static (string Path, long WriteTicks, long Length)? GetFileStamp(GH_Document doc)
        {
            if (string.IsNullOrEmpty(doc.FilePath)) return null;
            try
            {
                var file = new FileInfo(doc.FilePath);
                return file.Exists ? (file.FullName, file.LastWriteTimeUtc.Ticks, file.Length) :
                    ((string Path, long WriteTicks, long Length)?)null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
        }

        private void ReportSaveError(GH_Document doc, Exception ex)
        {
            if (doc != OnPingDocument()) return;
            _processError = $"Wire changes were applied, but the follow-up save failed: {ex.Message}";
            ScheduleOutputs(doc);
        }

        private bool Process(GH_Document doc, bool updateOutputs)
        {
            if (_processing || _monitor == null || Locked) return false;
            // Also guard save callbacks, which can run before another component solves.
            if (HasControllerConflict(doc))
            {
                _processError = ControllerConflict;
                if (updateOutputs) ScheduleOutputs(doc);
                return false;
            }
            try
            {
                _processing = true;
                _processError = null;
                _deferred = null;
                _monitor.ProcessAllWires();
                return true;
            }
            catch (Exception ex)
            {
                _processError = ex.Message;
                return false;
            }
            finally
            {
                _processing = false;
                if (updateOutputs) ScheduleOutputs(doc);
            }
        }

        private void ScheduleOutputs(GH_Document doc)
        {
            ExpireSolution(false);
            // Expiring clears messages, and no solve follows while the solver is disabled.
            ShowMessage();
            doc.ScheduleSolution(1);
        }

        private void ShowMessage()
        {
            if (_processError != null)
                AddRuntimeMessage(_processError == ControllerConflict ? GH_RuntimeMessageLevel.Warning
                    : GH_RuntimeMessageLevel.Error, _processError);
            else if (_deferred != null) AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, _deferred);
        }

        public override void RemovedFromDocument(GH_Document doc)
        {
            Unsubscribe();
            _monitor?.Dispose();
            _monitor = null;
            _monitorDocument = null;
            _processError = _deferred = null;
            _displayState.Clear();
            base.RemovedFromDocument(doc);
        }

        protected override Bitmap Icon
        {
            get
            {
#if NET7_0
                if (!OperatingSystem.IsWindows()) return null;
#endif
                var assembly = GetType().Assembly;
                foreach (var name in assembly.GetManifestResourceNames())
                    if (name.EndsWith("icon.png", StringComparison.OrdinalIgnoreCase))
                        using (var stream = assembly.GetManifestResourceStream(name))
                            if (stream != null) return new Bitmap(stream);
                return null;
            }
        }

        public override Guid ComponentGuid => new Guid("A100BFA4-603D-4609-8657-184298E7194C");
    }
}
