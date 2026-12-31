using System;
using System.Drawing;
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
        private double _lastFaint = DefaultFaint, _lastHidden = DefaultHidden, _lastGrid = DefaultGrid;
        private bool _lastDebug, _lastRefresh, _autoUpdate;
        private string _processError;
        private const string AutoDescription = "Update when the definition opens or this turns on. Saving never updates; use Refresh after layout changes";
        private const string ControllerConflict = "Multiple unlocked HopperWire components: lock or remove extras to resume wire updates.";

        public HopperWire() : base("Hopper Wire", "HopperWire",
            "Manage wire display by length and canvas layout", "Params", "Util") { }

        protected override void RegisterInputParams(GH_InputParamManager p)
        {
            p.AddNumberParameter("Faint Threshold", "Faint", "Faint above this canvas length; connections at or below it prevent ordinary hiding on their input", GH_ParamAccess.item, DefaultFaint);
            p.AddNumberParameter("Hidden Threshold", "Hidden", "Hide above this canvas length unless the input has a nearby connection; crossing X = 0 or Y = 0 always hides", GH_ParamAccess.item, DefaultHidden);
            p.AddNumberParameter("Spatial Grid Size", "Grid", "Cell size for crossing detection", GH_ParamAccess.item, DefaultGrid);
            p.AddBooleanParameter("Auto Update", "Auto", AutoDescription, GH_ParamAccess.item, true);
            p.AddBooleanParameter("Refresh", "Refresh", "Toggle false to true to update wires for the current layout", GH_ParamAccess.item, false);
            p.AddBooleanParameter("Debug", "Debug", "Include detailed processing messages", GH_ParamAccess.item, false);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager p)
        {
            p.AddTextParameter("Status", "Status", "Wire monitor status", GH_ParamAccess.item);
            p.AddTextParameter("Log", "Log", "Debug log", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess da)
        {
            // Settings apply to the whole document, so a list input must not run several passes.
            if (da.Iteration > 0) return;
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
            // Saved input values are not changes when a definition loads; only Auto updates then.
            bool newMonitor = _monitor == null || _monitorDocument != doc;
            bool settingsChanged = !newMonitor && (faint != _lastFaint || hidden != _lastHidden ||
                                   grid != _lastGrid || debug != _lastDebug);
            bool autoChanged = auto != _autoUpdate;
            bool refreshTriggered = !newMonitor && refresh && !_lastRefresh;
            _lastFaint = faint; _lastHidden = hidden; _lastGrid = grid;
            _lastDebug = debug; _lastRefresh = refresh; _autoUpdate = auto;

            // Keep tracking managed targets while settings change.
            if (newMonitor)
            {
                if (_monitorDocument != null && _monitorDocument != doc) _displayState.Clear();
                _monitor = new WireMonitor(doc, faint, hidden, (float)grid, debug, _displayState);
                _monitorDocument = doc;
            }
            else if (settingsChanged)
                _monitor.UpdateSettings(faint, hidden, (float)grid, debug);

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
                // Opening or placing the component is not an edit the user should have to undo.
                Process(!newMonitor && (!auto || refreshTriggered));
            if (_processError != null) AddRuntimeMessage(GH_RuntimeMessageLevel.Error, _processError);
            da.SetData(0, _processError != null ? $"Error: {_processError}"
                : _monitor.HasRun ? $"Processed {_monitor.WireCount} wires, {_monitor.ModifiedCount} changed"
                : "Wires not updated yet. Toggle Refresh to update.");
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
            _monitor = null;
            _monitorDocument = null;
            _processError = null;
            _displayState.Read(reader);
            bool read = base.Read(reader);
            // Files store input descriptions; older ones say Auto Update runs on save.
            if (Params.Input.Count > 3) Params.Input[3].Description = AutoDescription;
            return read;
        }

        private void Process(bool recordUndo)
        {
            try
            {
                _processError = null;
                _monitor.ProcessAllWires(recordUndo);
            }
            catch (Exception ex) { _processError = ex.Message; }
        }

        public override void RemovedFromDocument(GH_Document doc)
        {
            _monitor = null;
            _monitorDocument = null;
            _processError = null;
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
